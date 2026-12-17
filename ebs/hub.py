"""Concurrent channel connections and idempotent viewer tip requests."""

from __future__ import annotations

import asyncio
import re
import time
from dataclasses import dataclass
from typing import Any

from .auth import ViewerIdentity
from .layout import DEFAULT_LAYOUT, Layout

REQUEST_ID_RE = re.compile(r"[A-Za-z0-9_-]{16,64}", re.ASCII)
ALLOWED_OUTCOMES = frozenset(
    {"success", "user_not_found", "no_balance", "paused", "blocked", "error"}
)

ViewerKey = tuple[str, str]
RequestKey = tuple[str, str]


class RequestConflict(RuntimeError):
    """The viewer or request ID is already associated with another operation."""


@dataclass(eq=False)
class PendingRequest:
    request_id: str
    viewer: ViewerKey
    websocket: Any
    future: asyncio.Future[str]


@dataclass(frozen=True)
class CachedResult:
    viewer: ViewerKey
    outcome: str
    expires_at: float


class TipBotHub:
    def __init__(self, request_timeout: float = 10.0, result_ttl: float = 900.0):
        self.request_timeout = request_timeout
        self.result_ttl = result_ttl
        self._connections: dict[str, Any] = {}
        self._pending_by_viewer: dict[ViewerKey, PendingRequest] = {}
        self._pending_by_request: dict[RequestKey, PendingRequest] = {}
        self._results: dict[RequestKey, CachedResult] = {}
        self._layouts: dict[str, Layout] = {}
        self._layout_candidate_revisions: dict[Any, int] = {}
        self._lock = asyncio.Lock()

    @property
    def connected_count(self) -> int:
        return len(self._connections)

    def is_online(self, channel_id: str) -> bool:
        return channel_id in self._connections

    async def register(self, channel_id: str, websocket: Any) -> None:
        async with self._lock:
            previous = self._connections.get(channel_id)
            self._connections[channel_id] = websocket
            self._layout_candidate_revisions.pop(websocket, None)
        if previous is not None and previous is not websocket:
            try:
                await previous.close(code=1012, reason="Replaced by a new connection")
            except Exception:
                # A stale/broken socket must not prevent its replacement.
                pass

    async def unregister(self, channel_id: str, websocket: Any) -> None:
        pending_to_fail: list[PendingRequest] = []
        async with self._lock:
            if self._connections.get(channel_id) is websocket:
                del self._connections[channel_id]
            self._layout_candidate_revisions.pop(websocket, None)
            for pending in list(self._pending_by_request.values()):
                if pending.websocket is websocket:
                    pending_to_fail.append(pending)
            for pending in pending_to_fail:
                self._finish_locked(pending, "bot_unavailable", cache=False)

    def layout_for(self, channel_id: str) -> Layout:
        return self._layouts.get(channel_id, DEFAULT_LAYOUT)

    async def receive_layout(
        self, channel_id: str, websocket: Any, layout: Layout
    ) -> Layout | None:
        """Store only a newer layout from the channel's current connection."""
        async with self._lock:
            if self._connections.get(channel_id) is not websocket:
                return None
            current = self._layouts.get(channel_id, DEFAULT_LAYOUT)
            previous_candidate = self._layout_candidate_revisions.get(websocket)
            if previous_candidate is not None:
                if layout.revision < previous_candidate:
                    return None
                if layout.revision == previous_candidate:
                    # Identical messages dedupe; conflicting geometry is stale too.
                    return None

            effective_revision = max(layout.revision, current.revision + 1)
            effective = Layout(
                x=layout.x,
                y=layout.y,
                width=layout.width,
                height=layout.height,
                revision=effective_revision,
            )
            self._layouts[channel_id] = effective
            self._layout_candidate_revisions[websocket] = layout.revision
            return effective

    async def submit(self, identity: ViewerIdentity, request_id: str) -> str:
        viewer = (identity.channel_id, identity.user_id)
        request_key = (identity.channel_id, request_id)
        async with self._lock:
            self._purge_expired_results_locked()
            cached = self._results.get(request_key)
            if cached is not None:
                if cached.viewer != viewer:
                    raise RequestConflict("request_id_in_use")
                return cached.outcome

            existing_for_viewer = self._pending_by_viewer.get(viewer)
            if existing_for_viewer is not None:
                if existing_for_viewer.request_id != request_id:
                    raise RequestConflict("request_in_progress")
                pending = existing_for_viewer
                duplicate = True
            else:
                existing_for_request = self._pending_by_request.get(request_key)
                if existing_for_request is not None:
                    raise RequestConflict("request_id_in_use")
                websocket = self._connections.get(identity.channel_id)
                if websocket is None:
                    # Nothing was sent, so an immediate retry is safe.
                    return "bot_unavailable"
                loop = asyncio.get_running_loop()
                pending = PendingRequest(
                    request_id=request_id,
                    viewer=viewer,
                    websocket=websocket,
                    future=loop.create_future(),
                )
                self._pending_by_viewer[viewer] = pending
                self._pending_by_request[request_key] = pending
                duplicate = False

        if not duplicate:
            command = {
                "type": "consume_tip",
                "requestId": request_id,
                "channelId": identity.channel_id,
                "viewerId": identity.user_id,
            }
            try:
                await pending.websocket.send_json(command)
            except Exception:
                async with self._lock:
                    self._finish_locked(pending, "bot_unavailable", cache=False)

        try:
            return await asyncio.wait_for(
                asyncio.shield(pending.future), timeout=self.request_timeout
            )
        except TimeoutError:
            async with self._lock:
                if self._pending_by_request.get(request_key) is pending:
                    self._finish_locked(pending, "bot_unavailable", cache=False)
            # _finish_locked completes the future even when this caller timed out.
            return await pending.future

    async def receive_result(
        self, channel_id: str, websocket: Any, request_id: str, outcome: str
    ) -> bool:
        """Resolve only a request sent over this exact channel connection."""
        if not REQUEST_ID_RE.fullmatch(request_id) or outcome not in ALLOWED_OUTCOMES:
            return False
        pending: PendingRequest | None = None
        async with self._lock:
            candidate = self._pending_by_request.get((channel_id, request_id))
            if candidate is not None and candidate.websocket is websocket:
                pending = candidate
                self._finish_locked(pending, outcome, cache=True)
        if pending is not None:
            return True
        return False

    def _finish_locked(
        self, pending: PendingRequest, outcome: str, *, cache: bool
    ) -> None:
        request_key = (pending.viewer[0], pending.request_id)
        if self._pending_by_request.get(request_key) is not pending:
            return
        del self._pending_by_request[request_key]
        if self._pending_by_viewer.get(pending.viewer) is pending:
            del self._pending_by_viewer[pending.viewer]
        if cache:
            self._results[request_key] = CachedResult(
                viewer=pending.viewer,
                outcome=outcome,
                expires_at=time.monotonic() + self.result_ttl,
            )
        # TestClient and some ASGI servers may complete a result from another
        # event-loop thread. Thread-safe scheduling also works on a single loop.
        pending.future.get_loop().call_soon_threadsafe(
            _resolve_future, pending.future, outcome
        )

    def _purge_expired_results_locked(self) -> None:
        now = time.monotonic()
        expired = [key for key, value in self._results.items() if value.expires_at <= now]
        for key in expired:
            del self._results[key]


def _resolve_future(future: asyncio.Future[str], outcome: str) -> None:
    if not future.done():
        future.set_result(outcome)
