"""FastAPI application for the Twitch Video Overlay Extension."""

from __future__ import annotations

import json
import logging
from contextlib import asynccontextmanager

from fastapi import Depends, FastAPI, HTTPException, Response, WebSocket, WebSocketDisconnect
from fastapi.middleware.cors import CORSMiddleware
from pydantic import BaseModel, ConfigDict, Field, field_validator

from .auth import (
    LayoutViewerIdentity,
    ViewerIdentity,
    authenticate_tipbot,
    layout_viewer_identity,
    viewer_identity,
)
from .config import Settings
from .hub import REQUEST_ID_RE, RequestConflict, TipBotHub
from .layout import parse_layout
from .pubsub import PubSubPublisher


class TipRequest(BaseModel):
    model_config = ConfigDict(extra="forbid")

    requestId: str = Field(
        min_length=16,
        max_length=64,
    )

    @field_validator("requestId")
    @classmethod
    def validate_request_id(cls, value: str) -> str:
        if not REQUEST_ID_RE.fullmatch(value):
            raise ValueError("requestId contains invalid characters")
        return value


@asynccontextmanager
async def lifespan(application: FastAPI):
    await application.state.pubsub.start()
    try:
        yield
    finally:
        await application.state.pubsub.close()


def create_app(
    settings: Settings | None = None,
    *,
    pubsub_publisher: PubSubPublisher | None = None,
) -> FastAPI:
    settings = settings or Settings.from_env()
    channel_tokens = settings.load_channel_tokens()
    application = FastAPI(
        title="TipBot Extension EBS",
        docs_url=None,
        redoc_url=None,
        openapi_url=None,
        lifespan=lifespan,
    )
    application.state.settings = settings
    application.state.hub = TipBotHub(
        request_timeout=settings.request_timeout_seconds,
        result_ttl=settings.result_ttl_seconds,
    )
    application.state.pubsub = pubsub_publisher or PubSubPublisher(
        extension_secret=settings.decoded_extension_secret(),
        extension_client_id=settings.resolved_extension_client_id(),
    )

    if settings.extension_origin:
        application.add_middleware(
            CORSMiddleware,
            allow_origins=[settings.extension_origin],
            allow_credentials=False,
            allow_methods=["GET", "POST"],
            allow_headers=["Authorization", "Content-Type"],
            max_age=600,
        )

    @application.get("/health")
    async def health() -> dict[str, str | int]:
        return {
            "status": "ok",
            "connectedChannels": application.state.hub.connected_count,
        }

    @application.get("/api/status")
    async def status(
        identity: ViewerIdentity = Depends(viewer_identity),
    ) -> dict[str, bool]:
        return {
            "linked": True,
            "botOnline": application.state.hub.is_online(identity.channel_id),
        }

    @application.get("/api/layout")
    async def layout(
        response: Response,
        identity: LayoutViewerIdentity = Depends(layout_viewer_identity),
    ) -> dict[str, str | float | int]:
        response.headers["Cache-Control"] = "no-store"
        return application.state.hub.layout_for(identity.channel_id).as_dict()

    @application.post("/api/tip")
    async def tip(
        body: TipRequest,
        identity: ViewerIdentity = Depends(viewer_identity),
    ) -> dict[str, str]:
        try:
            outcome = await application.state.hub.submit(identity, body.requestId)
        except RequestConflict as exc:
            raise HTTPException(status_code=409, detail=str(exc)) from exc
        return {"requestId": body.requestId, "outcome": outcome}

    @application.websocket("/ws/tipbot")
    async def tipbot(websocket: WebSocket) -> None:
        channel_id = await authenticate_tipbot(websocket, channel_tokens)
        if channel_id is None:
            return
        await websocket.accept()
        await application.state.hub.register(channel_id, websocket)
        try:
            while True:
                raw = await websocket.receive_text()
                if len(raw) > 4096:
                    continue
                try:
                    message = json.loads(raw)
                except (json.JSONDecodeError, TypeError):
                    continue
                if not isinstance(message, dict):
                    continue
                if message.get("type") == "tip_result":
                    request_id = message.get("requestId")
                    outcome = message.get("outcome")
                    if not isinstance(request_id, str) or not isinstance(outcome, str):
                        continue
                    await application.state.hub.receive_result(
                        channel_id, websocket, request_id, outcome
                    )
                    continue
                if message.get("type") == "layout":
                    new_layout = parse_layout(message)
                    if new_layout is None:
                        continue
                    accepted = await application.state.hub.receive_layout(
                        channel_id, websocket, new_layout
                    )
                    if accepted is not None:
                        try:
                            await application.state.pubsub.publish(channel_id, accepted)
                        except Exception:
                            logging.warning("Twitch PubSub queue failed: layout_ignored")
        except WebSocketDisconnect:
            pass
        finally:
            await application.state.hub.unregister(channel_id, websocket)

    return application
