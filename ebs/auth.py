"""Twitch Extension JWT and local TipBot channel authentication."""

from __future__ import annotations

import hmac
import logging
from dataclasses import dataclass

import jwt
from fastapi import Header, HTTPException, Request, WebSocket


@dataclass(frozen=True)
class ViewerIdentity:
    channel_id: str
    user_id: str
    opaque_user_id: str


@dataclass(frozen=True)
class LayoutViewerIdentity:
    channel_id: str
    opaque_user_id: str


def _bearer_token(authorization: str | None) -> str:
    if not authorization:
        raise HTTPException(status_code=401, detail="missing_bearer_token")
    scheme, separator, token = authorization.partition(" ")
    if scheme.lower() != "bearer" or not separator or not token.strip():
        raise HTTPException(status_code=401, detail="invalid_bearer_token")
    return token.strip()


async def viewer_identity(
    request: Request, authorization: str | None = Header(default=None)
) -> ViewerIdentity:
    token = _bearer_token(authorization)
    try:
        claims = jwt.decode(
            token,
            request.app.state.settings.decoded_extension_secret(),
            algorithms=["HS256"],
            options={"require": ["exp", "channel_id", "opaque_user_id"]},
        )
    except jwt.PyJWTError as exc:
        logging.warning("Twitch JWT rejected: invalid_twitch_jwt")
        raise HTTPException(status_code=401, detail="invalid_twitch_jwt") from exc

    channel_id = claims.get("channel_id")
    opaque_user_id = claims.get("opaque_user_id")
    user_id = claims.get("user_id")
    if (
        not isinstance(channel_id, str)
        or not channel_id.isascii()
        or not channel_id.isdigit()
    ):
        logging.warning("Twitch JWT rejected: invalid_twitch_jwt")
        raise HTTPException(status_code=401, detail="invalid_twitch_jwt")
    if not isinstance(opaque_user_id, str) or not opaque_user_id.startswith("U"):
        logging.warning("Twitch JWT rejected: anonymous_identity")
        raise HTTPException(status_code=401, detail="anonymous_identity")
    if not isinstance(user_id, str) or not user_id.isascii() or not user_id.isdigit():
        logging.warning("Twitch JWT rejected: unlinked_identity")
        raise HTTPException(status_code=401, detail="unlinked_identity")

    return ViewerIdentity(channel_id, user_id, opaque_user_id)


async def layout_viewer_identity(
    request: Request, authorization: str | None = Header(default=None)
) -> LayoutViewerIdentity:
    """Read-only layout access for both linked and anonymous Twitch viewers."""
    token = _bearer_token(authorization)
    try:
        claims = jwt.decode(
            token,
            request.app.state.settings.decoded_extension_secret(),
            algorithms=["HS256"],
            options={"require": ["exp", "channel_id", "opaque_user_id"]},
        )
    except jwt.PyJWTError as exc:
        logging.warning("Twitch layout JWT rejected: invalid_twitch_jwt")
        raise HTTPException(status_code=401, detail="invalid_twitch_jwt") from exc

    channel_id = claims.get("channel_id")
    opaque_user_id = claims.get("opaque_user_id")
    if (
        not isinstance(channel_id, str)
        or not channel_id.isascii()
        or not channel_id.isdigit()
        or not isinstance(opaque_user_id, str)
        or len(opaque_user_id) < 2
        or opaque_user_id[0] not in {"A", "U"}
    ):
        logging.warning("Twitch layout JWT rejected: invalid_twitch_jwt")
        raise HTTPException(status_code=401, detail="invalid_twitch_jwt")

    return LayoutViewerIdentity(channel_id, opaque_user_id)


async def authenticate_tipbot(
    websocket: WebSocket, channel_tokens: dict[str, str]
) -> str | None:
    """Validate header-only channel credentials; never accept URL tokens."""
    channel_id = websocket.headers.get("x-channel-id", "")
    authorization = websocket.headers.get("authorization", "")
    scheme, separator, token = authorization.partition(" ")
    expected = channel_tokens.get(channel_id)
    if (
        not channel_id.isascii()
        or not channel_id.isdigit()
        or scheme.lower() != "bearer"
        or not separator
        or expected is None
        or not hmac.compare_digest(token.strip(), expected)
    ):
        await websocket.close(code=4401, reason="Unauthorized")
        return None
    return channel_id
