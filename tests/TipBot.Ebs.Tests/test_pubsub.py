from __future__ import annotations

import asyncio
import json
import unittest

import httpx
import jwt

from ebs.layout import Layout
from ebs.pubsub import (
    PUBSUB_MAX_429_ATTEMPTS,
    PUBSUB_MAX_429_DELAY_SECONDS,
    PUBSUB_MIN_INTERVAL_SECONDS,
    PUBSUB_RETRY_BACKOFF_SECONDS,
    PUBSUB_RETRY_DELAY_SECONDS,
    PUBSUB_URL,
    PubSubPublisher,
)

RAW_SECRET = b"pubsub-test-secret-that-is-not-a-real-secret"
CHANNEL_ID = "123456"
OTHER_CHANNEL_ID = "654321"
CLIENT_ID = "layout-client"


class FakeClock:
    def __init__(self) -> None:
        self.now = 1000.0
        self.wall = 1_760_000_000.0
        self.sleeps: list[float] = []

    def monotonic(self) -> float:
        return self.now

    def time(self) -> float:
        return self.wall

    def advance(self, delay: float) -> None:
        self.now += delay
        self.wall += delay

    async def sleep(self, delay: float) -> None:
        self.sleeps.append(delay)
        self.advance(delay)
        await asyncio.sleep(0)


def sample_layout(revision: int = 1) -> Layout:
    return Layout(0.1, 0.2, 0.3, 0.4, revision)


class PubSubTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self) -> None:
        self.clock = FakeClock()
        self.requests: list[httpx.Request] = []
        self.responses: list[httpx.Response | Exception] = []
        self.request_times: list[float] = []
        self.client = httpx.AsyncClient(transport=httpx.MockTransport(self._handle))
        self.publisher = PubSubPublisher(
            extension_secret=RAW_SECRET,
            extension_client_id=CLIENT_ID,
            client=self.client,
            monotonic=self.clock.monotonic,
            wall_time=self.clock.time,
            sleep=self.clock.sleep,
        )

    async def asyncTearDown(self) -> None:
        await self.publisher.close()
        await self.client.aclose()

    def _handle(self, request: httpx.Request) -> httpx.Response:
        self.requests.append(request)
        self.request_times.append(self.clock.now)
        if self.responses:
            result = self.responses.pop(0)
            if isinstance(result, Exception):
                raise result
            return result
        return httpx.Response(200)

    async def _wait_for_requests(self, count: int) -> None:
        for _ in range(100):
            if len(self.requests) >= count:
                await asyncio.sleep(0)
                return
            await asyncio.sleep(0)
        self.fail(f"expected {count} PubSub requests, got {len(self.requests)}")

    async def _advance_and_wake(self, delay: float) -> None:
        self.clock.advance(delay)
        self.publisher._wake.set()
        await asyncio.sleep(0)

    async def _settle(self) -> None:
        for _ in range(5):
            await asyncio.sleep(0)

    def _request_layout(self, index: int = -1) -> dict:
        return json.loads(json.loads(self.requests[index].content)["message"])

    async def test_exact_helix_jwt_headers_and_string_layout_body(self) -> None:
        await self.publisher.start()
        await self.publisher.publish(CHANNEL_ID, sample_layout(7))
        await self._wait_for_requests(1)
        self.assertEqual(len(self.requests), 1)
        request = self.requests[0]
        self.assertEqual(request.method, "POST")
        self.assertEqual(str(request.url), PUBSUB_URL)
        self.assertEqual(request.headers["Client-ID"], CLIENT_ID)

        scheme, token = request.headers["Authorization"].split(" ", 1)
        self.assertEqual(scheme, "Bearer")
        claims = jwt.decode(
            token,
            RAW_SECRET,
            algorithms=["HS256"],
            options={"verify_exp": False},
        )
        self.assertEqual(
            claims,
            {
                "role": "external",
                "channel_id": CHANNEL_ID,
                "exp": int(self.clock.time()) + 60,
                "pubsub_perms": {"send": ["broadcast"]},
            },
        )
        self.assertEqual(
            jwt.get_unverified_header(token), {"alg": "HS256", "typ": "JWT"}
        )

        message = json.dumps(sample_layout(7).as_dict(), separators=(",", ":"))
        expected = {
            "target": ["broadcast"],
            "broadcaster_id": CHANNEL_ID,
            "is_global_broadcast": False,
            "message": message,
        }
        self.assertEqual(
            request.content.decode("utf-8"),
            json.dumps(expected, separators=(",", ":")),
        )
        self.assertIsInstance(json.loads(request.content)["message"], str)
        self.assertNotIn(RAW_SECRET.decode(), request.content.decode("utf-8"))

    async def test_burst_coalesces_to_latest_value_and_paces_at_least_1_05s(self) -> None:
        self.assertEqual(PUBSUB_MIN_INTERVAL_SECONDS, 1.05)
        await self.publisher.start()
        await self.publisher.publish(CHANNEL_ID, sample_layout(1))
        await self._wait_for_requests(1)
        await self.publisher.publish(CHANNEL_ID, sample_layout(2))
        await self.publisher.publish(CHANNEL_ID, sample_layout(3))
        await self.publisher.publish(CHANNEL_ID, sample_layout(4))
        await self._wait_for_requests(2)
        await self._settle()

        self.assertEqual(len(self.requests), 2)
        self.assertGreaterEqual(
            self.request_times[1] - self.request_times[0],
            PUBSUB_MIN_INTERVAL_SECONDS,
        )
        self.assertEqual(self._request_layout()["revision"], 4)

    async def test_429_honors_capped_ratelimit_reset_without_blocking_worker(self) -> None:
        self.responses = [
            httpx.Response(
                429,
                headers={"Ratelimit-Reset": str(self.clock.time() + 3.0)},
            ),
            httpx.Response(200),
        ]
        await self.publisher.start()
        await self.publisher.publish(CHANNEL_ID, sample_layout())
        await self._wait_for_requests(1)
        self.assertEqual(len(self.requests), 1)
        pending = self.publisher._pending[CHANNEL_ID]
        self.assertAlmostEqual(pending.due_at - self.clock.now, 3.0)

        await self._advance_and_wake(3.0)
        await self._wait_for_requests(2)
        self.assertEqual(len(self.requests), 2)
        self.assertGreaterEqual(
            self.request_times[1] - self.request_times[0],
            PUBSUB_MIN_INTERVAL_SECONDS,
        )
        self.assertEqual(self.publisher._pending, {})

    async def test_503_retry_is_bounded_then_existing_layout_retries_after_30s(self) -> None:
        self.responses = [httpx.Response(503), httpx.Response(503), httpx.Response(200)]
        await self.publisher.start()
        await self.publisher.publish(CHANNEL_ID, sample_layout(8))
        await self._wait_for_requests(1)
        pending = self.publisher._pending[CHANNEL_ID]
        self.assertAlmostEqual(
            pending.due_at - self.clock.now, PUBSUB_RETRY_BACKOFF_SECONDS
        )

        await self._advance_and_wake(PUBSUB_RETRY_BACKOFF_SECONDS)
        await self._wait_for_requests(2)
        self.assertGreaterEqual(
            self.request_times[1] - self.request_times[0],
            PUBSUB_MIN_INTERVAL_SECONDS,
        )
        pending = self.publisher._pending[CHANNEL_ID]
        self.assertAlmostEqual(
            pending.due_at - self.clock.now, PUBSUB_RETRY_DELAY_SECONDS
        )

        await self._advance_and_wake(PUBSUB_RETRY_DELAY_SECONDS)
        await self._wait_for_requests(3)
        self.assertEqual(len(self.requests), 3)
        self.assertEqual(self._request_layout()["revision"], 8)
        self.assertEqual(self.publisher._pending, {})

    async def test_network_error_is_bounded_then_existing_layout_retries(self) -> None:
        self.responses = [
            httpx.ConnectError("network unavailable"),
            httpx.ConnectError("network still unavailable"),
            httpx.Response(200),
        ]
        await self.publisher.start()
        await self.publisher.publish(CHANNEL_ID, sample_layout(9))
        await self._wait_for_requests(1)
        await self._advance_and_wake(PUBSUB_RETRY_BACKOFF_SECONDS)
        await self._wait_for_requests(2)
        self.assertEqual(self.publisher._pending[CHANNEL_ID].layout.revision, 9)

        await self._advance_and_wake(PUBSUB_RETRY_DELAY_SECONDS)
        await self._wait_for_requests(3)
        self.assertEqual(len(self.requests), 3)
        self.assertEqual(self._request_layout()["revision"], 9)
        self.assertEqual(self.publisher._pending, {})

    async def test_persistent_429_attempts_and_delay_are_capped(self) -> None:
        self.responses = [
            httpx.Response(
                429,
                headers={"Ratelimit-Reset": str(self.clock.wall + 10000)},
            )
            for _ in range(PUBSUB_MAX_429_ATTEMPTS * 2)
        ]
        await self.publisher.start()
        await self.publisher.publish(CHANNEL_ID, sample_layout())
        total_attempts = PUBSUB_MAX_429_ATTEMPTS * 2
        for attempt in range(1, total_attempts + 1):
            await self._wait_for_requests(attempt)
            if attempt == total_attempts:
                break
            delay = (
                PUBSUB_RETRY_DELAY_SECONDS
                if attempt == PUBSUB_MAX_429_ATTEMPTS
                else PUBSUB_MAX_429_DELAY_SECONDS
            )
            await self._advance_and_wake(delay)

        await self._settle()
        self.assertEqual(len(self.requests), total_attempts)
        self.assertEqual(self.publisher._pending, {})
        self.assertAlmostEqual(
            self.request_times[1] - self.request_times[0],
            PUBSUB_MAX_429_DELAY_SECONDS,
        )
        await self._advance_and_wake(1000)
        await self._settle()
        self.assertEqual(len(self.requests), total_attempts)

    async def test_rate_limited_channel_does_not_stall_other_channels(self) -> None:
        self.responses = [
            httpx.Response(
                429,
                headers={"Ratelimit-Reset": str(self.clock.wall + 10000)},
            ),
            httpx.Response(200),
            httpx.Response(200),
        ]
        await self.publisher.start()
        await self.publisher.publish(CHANNEL_ID, sample_layout(1))
        await self._wait_for_requests(1)
        await self.publisher.publish(OTHER_CHANNEL_ID, sample_layout(2))
        await self._wait_for_requests(2)

        self.assertEqual(
            json.loads(self.requests[1].content)["broadcaster_id"], OTHER_CHANNEL_ID
        )
        self.assertIn(CHANNEL_ID, self.publisher._pending)
        await self._advance_and_wake(PUBSUB_MAX_429_DELAY_SECONDS)
        await self._wait_for_requests(3)
        self.assertEqual(
            json.loads(self.requests[2].content)["broadcaster_id"], CHANNEL_ID
        )

    async def test_newer_layout_supersedes_rate_limit_and_resets_immediate_delivery(self) -> None:
        self.responses = [
            httpx.Response(
                429,
                headers={"Ratelimit-Reset": str(self.clock.wall + 10000)},
            ),
            httpx.Response(200),
        ]
        await self.publisher.start()
        await self.publisher.publish(CHANNEL_ID, sample_layout(1))
        await self._wait_for_requests(1)
        self.assertIn(CHANNEL_ID, self.publisher._pending)

        await self.publisher.publish(CHANNEL_ID, sample_layout(2))
        await self._wait_for_requests(2)
        self.assertEqual(self._request_layout()["revision"], 2)
        self.assertEqual(self.publisher._pending, {})

    async def test_newer_layout_supersedes_final_transient_failure(self) -> None:
        self.responses = [httpx.Response(503), httpx.Response(503), httpx.Response(200)]
        await self.publisher.start()
        await self.publisher.publish(CHANNEL_ID, sample_layout(1))
        await self._wait_for_requests(1)
        await self._advance_and_wake(PUBSUB_RETRY_BACKOFF_SECONDS)
        await self._wait_for_requests(2)
        self.assertIn(CHANNEL_ID, self.publisher._pending)

        await self.publisher.publish(CHANNEL_ID, sample_layout(2))
        await self._wait_for_requests(3)
        self.assertEqual(self._request_layout()["revision"], 2)
        self.assertEqual(self.publisher._pending, {})

    async def test_permanent_errors_are_not_blindly_retried_but_get_bounded_recovery(self) -> None:
        for status in (400, 401, 403, 404, 422, 500):
            with self.subTest(status=status):
                before = len(self.requests)
                self.responses = [httpx.Response(status)]
                result = await self.publisher._attempt(CHANNEL_ID, sample_layout())
                self.assertEqual(result.outcome, "permanent")
                self.assertEqual(len(self.requests), before + 1)

        self.responses = [httpx.Response(400), httpx.Response(200)]
        before = len(self.requests)
        await self.publisher.start()
        await self.publisher.publish(CHANNEL_ID, sample_layout(10))
        await self._wait_for_requests(before + 1)
        await self._settle()
        self.assertEqual(len(self.requests), before + 1)
        await self._advance_and_wake(PUBSUB_RETRY_DELAY_SECONDS)
        await self._wait_for_requests(before + 2)
        self.assertEqual(self.publisher._pending, {})

    async def test_one_worker_lifecycle_is_idempotent_and_clean(self) -> None:
        await self.publisher.start()
        task = self.publisher._task
        self.assertIsNotNone(task)
        await self.publisher.start()
        self.assertIs(self.publisher._task, task)
        await self.publisher.close()
        self.assertTrue(task.done())
        self.assertIsNone(self.publisher._task)
        self.assertEqual(self.publisher._pending, {})

    async def test_shutdown_cancels_a_scheduled_retry(self) -> None:
        self.responses = [httpx.Response(503), httpx.Response(503)]
        await self.publisher.start()
        await self.publisher.publish(CHANNEL_ID, sample_layout())
        await self._wait_for_requests(1)
        await self._advance_and_wake(PUBSUB_RETRY_BACKOFF_SECONDS)
        await self._wait_for_requests(2)
        self.assertIn(CHANNEL_ID, self.publisher._pending)
        task = self.publisher._task
        await self.publisher.close()
        self.assertTrue(task.done())
        self.assertEqual(self.publisher._pending, {})


if __name__ == "__main__":
    unittest.main()
