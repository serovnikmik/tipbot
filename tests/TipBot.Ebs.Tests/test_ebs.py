from __future__ import annotations

import asyncio
import base64
import json
import tempfile
import time
import unittest
from pathlib import Path

import jwt
from fastapi.testclient import TestClient
from starlette.websockets import WebSocketDisconnect

from ebs.app import create_app
from ebs.auth import ViewerIdentity
from ebs.config import Settings
from ebs.hub import RequestConflict, TipBotHub


RAW_SECRET = b"local-test-secret-that-is-not-a-real-secret"
ENCODED_SECRET = base64.b64encode(RAW_SECRET).decode("ascii")
CHANNEL_ID = "123456"
USER_ID = "7890"
CHANNEL_TOKEN = "local-test-channel-token"
VALID_REQUEST_ID = "01234567-89ab-4def-8123-456789abcdef"


def make_token(
    *,
    secret: bytes = RAW_SECRET,
    exp: int | None = None,
    opaque_user_id: str = "U-local-viewer",
    user_id: str | None = USER_ID,
    channel_id: str = CHANNEL_ID,
) -> str:
    claims = {
        "exp": int(time.time()) + 300 if exp is None else exp,
        "channel_id": channel_id,
        "opaque_user_id": opaque_user_id,
    }
    if user_id is not None:
        claims["user_id"] = user_id
    return jwt.encode(claims, secret, algorithm="HS256")


def bearer(token: str | None = None) -> dict[str, str]:
    return {"Authorization": "Bearer " + (token or make_token())}


class EbsTests(unittest.TestCase):
    def setUp(self) -> None:
        self.temp_dir = tempfile.TemporaryDirectory()
        channels_file = Path(self.temp_dir.name) / "channels.json"
        channels_file.write_text(
            json.dumps({"channels": {CHANNEL_ID: CHANNEL_TOKEN}}), encoding="utf-8"
        )
        self.settings = Settings(
            extension_secret=ENCODED_SECRET,
            channels_file=channels_file,
            request_timeout_seconds=0.08,
            result_ttl_seconds=60,
            extension_origin="https://local-example.ext-twitch.tv",
        )
        self.app = create_app(self.settings)
        self.client = TestClient(self.app)

    def tearDown(self) -> None:
        self.client.close()
        self.temp_dir.cleanup()

    def test_health_has_no_configuration_details(self) -> None:
        response = self.client.get("/health")
        self.assertEqual(response.status_code, 200)
        self.assertEqual(response.json(), {"status": "ok", "connectedChannels": 0})

    def test_valid_jwt_status(self) -> None:
        response = self.client.get("/api/status", headers=bearer())
        self.assertEqual(response.status_code, 200)
        self.assertEqual(response.json(), {"linked": True, "botOnline": False})

    def test_valid_jwt_tip_offline_is_not_success(self) -> None:
        response = self.client.post(
            "/api/tip", headers=bearer(), json={"requestId": VALID_REQUEST_ID}
        )
        self.assertEqual(response.status_code, 200)
        self.assertEqual(
            response.json(),
            {"requestId": VALID_REQUEST_ID, "outcome": "bot_unavailable"},
        )

    def test_bad_signature(self) -> None:
        token = make_token(secret=b"different-local-test-key")
        response = self.client.get("/api/status", headers=bearer(token))
        self.assertEqual(response.status_code, 401)

    def test_expired(self) -> None:
        token = make_token(exp=int(time.time()) - 60)
        response = self.client.get("/api/status", headers=bearer(token))
        self.assertEqual(response.status_code, 401)

    def test_missing_expiration_is_rejected(self) -> None:
        claims = {
            "channel_id": CHANNEL_ID,
            "opaque_user_id": "U-local-viewer",
            "user_id": USER_ID,
        }
        token = jwt.encode(claims, RAW_SECRET, algorithm="HS256")
        response = self.client.get("/api/status", headers=bearer(token))
        self.assertEqual(response.status_code, 401)

    def test_anonymous_is_rejected(self) -> None:
        token = make_token(opaque_user_id="A-anonymous", user_id=None)
        response = self.client.get("/api/status", headers=bearer(token))
        self.assertEqual(response.status_code, 401)
        self.assertEqual(response.json()["detail"], "anonymous_identity")

    def test_missing_user_is_rejected(self) -> None:
        token = make_token(user_id=None)
        response = self.client.get("/api/status", headers=bearer(token))
        self.assertEqual(response.status_code, 401)
        self.assertEqual(response.json()["detail"], "unlinked_identity")

    def test_non_numeric_user_is_rejected(self) -> None:
        response = self.client.get(
            "/api/status", headers=bearer(make_token(user_id="not-numeric"))
        )
        self.assertEqual(response.status_code, 401)

    def test_request_id_validation(self) -> None:
        invalid = [
            "short",
            "x" * 65,
            "0123456789abcdef space",
            "0123456789abcdef!",
            "0123456789abcdeф",
            "0123456789abcdef\n",
            "0123456789abcdef\t",
            "",
        ]
        for request_id in invalid:
            with self.subTest(request_id=request_id):
                response = self.client.post(
                    "/api/tip", headers=bearer(), json={"requestId": request_id}
                )
                self.assertEqual(response.status_code, 422)

        response = self.client.post(
            "/api/tip", headers=bearer(), json={"requestId": 1234567890123456}
        )
        self.assertEqual(response.status_code, 422)

    def test_body_cannot_supply_identity(self) -> None:
        response = self.client.post(
            "/api/tip",
            headers=bearer(),
            json={
                "requestId": VALID_REQUEST_ID,
                "channelId": "attacker",
                "userId": "attacker",
            },
        )
        self.assertEqual(response.status_code, 422)

    def test_channel_token_auth(self) -> None:
        with self.client.websocket_connect(
            "/ws/tipbot",
            headers={
                "X-Channel-Id": CHANNEL_ID,
                "Authorization": "Bearer " + CHANNEL_TOKEN,
            },
        ):
            self.assertTrue(self.app.state.hub.is_online(CHANNEL_ID))
        self.assertFalse(self.app.state.hub.is_online(CHANNEL_ID))

        with self.assertRaises(WebSocketDisconnect) as rejected:
            with self.client.websocket_connect(
                "/ws/tipbot",
                headers={
                    "X-Channel-Id": CHANNEL_ID,
                    "Authorization": "Bearer wrong-token",
                },
            ):
                pass
        self.assertEqual(rejected.exception.code, 4401)

    def test_malformed_json_does_not_disconnect_bot(self) -> None:
        with self._bot_connection() as bot:
            bot.send_text("{not-json")
            bot.send_text("null")
            bot.send_text('{"type":"tip_result","requestId":7}')
            self.assertTrue(self.app.state.hub.is_online(CHANNEL_ID))
        self.assertFalse(self.app.state.hub.is_online(CHANNEL_ID))

    def test_cors_is_limited_to_configured_twitch_origin(self) -> None:
        response = self.client.options(
            "/api/tip",
            headers={
                "Origin": "https://local-example.ext-twitch.tv",
                "Access-Control-Request-Method": "POST",
                "Access-Control-Request-Headers": "authorization,content-type",
            },
        )
        self.assertEqual(response.status_code, 200)
        self.assertEqual(
            response.headers["access-control-allow-origin"],
            "https://local-example.ext-twitch.tv",
        )

    def _bot_connection(self):
        return self.client.websocket_connect(
            "/ws/tipbot",
            headers={
                "X-Channel-Id": CHANNEL_ID,
                "Authorization": "Bearer " + CHANNEL_TOKEN,
            },
        )


class FakeWebSocket:
    def __init__(self) -> None:
        self.sent = []
        self.closed = False

    async def send_json(self, message) -> None:
        self.sent.append(message)

    async def close(self, code: int, reason: str) -> None:
        self.closed = True


class HubTests(unittest.IsolatedAsyncioTestCase):
    def setUp(self) -> None:
        self.hub = TipBotHub(request_timeout=0.1, result_ttl=60)
        self.identity = ViewerIdentity(CHANNEL_ID, USER_ID, "U-local")
        self.bot = FakeWebSocket()

    async def test_duplicate_inflight_and_completed_replay_do_not_forward_twice(self) -> None:
        await self.hub.register(CHANNEL_ID, self.bot)
        first = asyncio.create_task(self.hub.submit(self.identity, VALID_REQUEST_ID))
        await asyncio.sleep(0)
        second = asyncio.create_task(self.hub.submit(self.identity, VALID_REQUEST_ID))
        await asyncio.sleep(0)
        self.assertEqual(
            self.bot.sent,
            [{
                "type": "consume_tip",
                "requestId": VALID_REQUEST_ID,
                "channelId": CHANNEL_ID,
                "viewerId": USER_ID,
            }],
        )

        resolved = await self.hub.receive_result(
            CHANNEL_ID, self.bot, VALID_REQUEST_ID, "success"
        )
        self.assertTrue(resolved)
        self.assertEqual(await first, "success")
        self.assertEqual(await second, "success")

        replay = await self.hub.submit(self.identity, VALID_REQUEST_ID)
        self.assertEqual(replay, "success")
        self.assertEqual(len(self.bot.sent), 1)

    async def test_blocked_result_resolves_and_is_cached(self) -> None:
        await self.hub.register(CHANNEL_ID, self.bot)
        request = asyncio.create_task(self.hub.submit(self.identity, VALID_REQUEST_ID))
        await asyncio.sleep(0)
        resolved = await self.hub.receive_result(
            CHANNEL_ID, self.bot, VALID_REQUEST_ID, "blocked"
        )
        self.assertTrue(resolved)
        self.assertEqual(await request, "blocked")
        replay = await self.hub.submit(self.identity, VALID_REQUEST_ID)
        self.assertEqual(replay, "blocked")
        self.assertEqual(len(self.bot.sent), 1)

    async def test_one_inflight_per_viewer(self) -> None:
        await self.hub.register(CHANNEL_ID, self.bot)
        first = asyncio.create_task(self.hub.submit(self.identity, VALID_REQUEST_ID))
        await asyncio.sleep(0)
        with self.assertRaises(RequestConflict):
            await self.hub.submit(self.identity, "another-request-id-0001")
        await self.hub.receive_result(
            CHANNEL_ID, self.bot, VALID_REQUEST_ID, "no_balance"
        )
        self.assertEqual(await first, "no_balance")
        self.assertEqual(len(self.bot.sent), 1)

    async def test_timeout_returns_bot_unavailable(self) -> None:
        await self.hub.register(CHANNEL_ID, self.bot)
        outcome = await self.hub.submit(self.identity, VALID_REQUEST_ID)
        self.assertEqual(outcome, "bot_unavailable")
        self.assertEqual(len(self.bot.sent), 1)

    async def test_disconnect_finishes_pending_without_success(self) -> None:
        await self.hub.register(CHANNEL_ID, self.bot)
        request = asyncio.create_task(self.hub.submit(self.identity, VALID_REQUEST_ID))
        await asyncio.sleep(0)
        await self.hub.unregister(CHANNEL_ID, self.bot)
        self.assertEqual(await request, "bot_unavailable")


    async def test_unavailable_timeout_does_not_block_same_key_retry(self) -> None:
        await self.hub.register(CHANNEL_ID, self.bot)
        self.assertEqual(
            await self.hub.submit(self.identity, VALID_REQUEST_ID),
            "bot_unavailable",
        )
        self.assertEqual(len(self.bot.sent), 1)

        replacement = FakeWebSocket()
        await self.hub.register(CHANNEL_ID, replacement)
        retry = asyncio.create_task(self.hub.submit(self.identity, VALID_REQUEST_ID))
        await asyncio.sleep(0)
        self.assertEqual(len(replacement.sent), 1)
        self.assertEqual(replacement.sent[0]["requestId"], VALID_REQUEST_ID)
        retry.cancel()


if __name__ == "__main__":
    unittest.main()
