"""Bounded, latest-value Twitch Extension PubSub delivery."""

from __future__ import annotations

import asyncio
import contextlib
import json
import logging
import math
import time
from collections.abc import Awaitable, Callable
from dataclasses import dataclass

import httpx
import jwt

from .layout import Layout

PUBSUB_URL = "https://api.twitch.tv/helix/extensions/pubsub"
PUBSUB_MIN_INTERVAL_SECONDS = 1.05
PUBSUB_RETRY_BACKOFF_SECONDS = 0.25
PUBSUB_RETRY_DELAY_SECONDS = 30.0
PUBSUB_MAX_429_ATTEMPTS = 3
PUBSUB_MAX_429_DELAY_SECONDS = 5.0
PUBSUB_MAX_SCHEDULED_RETRIES = 1


@dataclass
class _PendingLayout:
    layout: Layout
    due_at: float
    transient_retried: bool = False
    rate_limit_attempts: int = 0
    scheduled_retries_remaining: int = PUBSUB_MAX_SCHEDULED_RETRIES


@dataclass(frozen=True)
class _AttemptResult:
    outcome: str
    retry_delay: float = 0.0


class PubSubPublisher:
    """One worker with one pending latest layout and retry schedule per channel."""

    def __init__(
        self,
        *,
        extension_secret: bytes,
        extension_client_id: str,
        client: httpx.AsyncClient | None = None,
        min_interval: float = PUBSUB_MIN_INTERVAL_SECONDS,
        retry_backoff: float = PUBSUB_RETRY_BACKOFF_SECONDS,
        monotonic: Callable[[], float] = time.monotonic,
        wall_time: Callable[[], float] = time.time,
        sleep: Callable[[float], Awaitable[None]] = asyncio.sleep,
    ) -> None:
        self._extension_secret = extension_secret
        self._extension_client_id = extension_client_id
        self._client = client
        self._owns_client = False
        self._min_interval = min_interval
        self._retry_backoff = retry_backoff
        self._monotonic = monotonic
        self._wall_time = wall_time
        self._sleep = sleep
        self._pending: dict[str, _PendingLayout] = {}
        self._lock = asyncio.Lock()
        self._wake = asyncio.Event()
        self._task: asyncio.Task[None] | None = None
        self._last_attempt_at: float | None = None

    async def start(self) -> None:
        if self._task is not None and not self._task.done():
            return
        if self._client is None:
            self._client = httpx.AsyncClient(timeout=5.0)
            self._owns_client = True
        self._task = asyncio.create_task(self._run(), name="tipbot-layout-pubsub")

    async def close(self) -> None:
        task = self._task
        self._task = None
        if task is not None:
            task.cancel()
            with contextlib.suppress(asyncio.CancelledError):
                await task
        async with self._lock:
            self._pending.clear()
            self._wake.clear()
        if self._owns_client and self._client is not None:
            await self._client.aclose()
            self._client = None
            self._owns_client = False

    async def publish(self, channel_id: str, layout: Layout) -> None:
        """A newer layout supersedes failures and becomes immediately deliverable."""
        async with self._lock:
            self._pending[channel_id] = _PendingLayout(
                layout=layout,
                due_at=self._monotonic(),
            )
            self._wake.set()

    async def _run(self) -> None:
        while True:
            channel_id, pending = await self._next_pending()
            try:
                result = await self._attempt(channel_id, pending.layout)
            except Exception:
                # A transport/client bug must never terminate delivery or affect tips.
                logging.warning("Twitch PubSub delivery failed: unexpected_error")
                result = _AttemptResult("permanent")
            if result.outcome != "success":
                await self._requeue_or_finish(channel_id, pending, result)

    async def _next_pending(self) -> tuple[str, _PendingLayout]:
        while True:
            async with self._lock:
                now = self._monotonic()
                for channel_id, pending in self._pending.items():
                    if pending.due_at <= now:
                        del self._pending[channel_id]
                        return channel_id, pending
                timeout = None
                if self._pending:
                    timeout = max(
                        0.0,
                        min(item.due_at for item in self._pending.values()) - now,
                    )
                self._wake.clear()

            if timeout is None:
                await self._wake.wait()
            else:
                with contextlib.suppress(TimeoutError):
                    await asyncio.wait_for(self._wake.wait(), timeout=timeout)

    async def _attempt(self, channel_id: str, layout: Layout) -> _AttemptResult:
        try:
            response = await self._post(channel_id, layout)
        except httpx.RequestError:
            logging.warning("Twitch PubSub delivery failed: network_error")
            return _AttemptResult("transient", self._retry_backoff)

        if 200 <= response.status_code < 300:
            return _AttemptResult("success")
        if response.status_code == 429:
            logging.warning("Twitch PubSub rate limited: status=429")
            return _AttemptResult("rate_limited", self._rate_limit_delay(response))
        if response.status_code == 503:
            logging.warning("Twitch PubSub delivery failed: status=503")
            return _AttemptResult("transient", self._retry_backoff)

        logging.warning("Twitch PubSub delivery failed: status=%s", response.status_code)
        return _AttemptResult("permanent")

    async def _requeue_or_finish(
        self,
        channel_id: str,
        pending: _PendingLayout,
        result: _AttemptResult,
    ) -> None:
        async with self._lock:
            # A layout published while this request was in flight always wins.
            if channel_id in self._pending:
                return

            now = self._monotonic()
            if result.outcome == "rate_limited":
                pending.rate_limit_attempts += 1
                if pending.rate_limit_attempts < PUBSUB_MAX_429_ATTEMPTS:
                    pending.due_at = now + result.retry_delay
                    self._pending[channel_id] = pending
                    self._wake.set()
                    return

            if result.outcome == "transient" and not pending.transient_retried:
                pending.transient_retried = True
                pending.due_at = now + result.retry_delay
                self._pending[channel_id] = pending
                self._wake.set()
                return

            if pending.scheduled_retries_remaining > 0:
                pending.scheduled_retries_remaining -= 1
                pending.transient_retried = False
                pending.rate_limit_attempts = 0
                pending.due_at = now + PUBSUB_RETRY_DELAY_SECONDS
                self._pending[channel_id] = pending
                self._wake.set()
                logging.warning("Twitch PubSub delivery scheduled: bounded_retry")
                return

            logging.warning("Twitch PubSub delivery stopped: retry_limit")

    async def _post(self, channel_id: str, layout: Layout) -> httpx.Response:
        if self._client is None:
            raise RuntimeError("PubSub client is not initialized")
        if self._last_attempt_at is not None:
            remaining = self._min_interval - (self._monotonic() - self._last_attempt_at)
            if remaining > 0:
                # Include timer resolution so floating-point rounding cannot go under 1.05s.
                await self._sleep(remaining + 0.000001)
        self._last_attempt_at = self._monotonic()

        claims = {
            "role": "external",
            "channel_id": channel_id,
            "exp": int(self._wall_time()) + 60,
            "pubsub_perms": {"send": ["broadcast"]},
        }
        token = jwt.encode(claims, self._extension_secret, algorithm="HS256")
        message = json.dumps(layout.as_dict(), separators=(",", ":"), allow_nan=False)
        body = {
            "target": ["broadcast"],
            "broadcaster_id": channel_id,
            "is_global_broadcast": False,
            "message": message,
        }
        return await self._client.post(
            PUBSUB_URL,
            headers={
                "Authorization": "Bearer " + token,
                "Client-ID": self._extension_client_id,
                "Content-Type": "application/json",
            },
            content=json.dumps(body, separators=(",", ":"), allow_nan=False).encode(
                "utf-8"
            ),
        )

    def _rate_limit_delay(self, response: httpx.Response) -> float:
        raw_reset = response.headers.get("Ratelimit-Reset")
        try:
            reset = float(raw_reset) if raw_reset is not None else math.nan
        except ValueError:
            reset = math.nan
        if not math.isfinite(reset):
            return min(self._min_interval, PUBSUB_MAX_429_DELAY_SECONDS)
        delay = max(0.0, reset - self._wall_time())
        return min(delay, PUBSUB_MAX_429_DELAY_SECONDS)
