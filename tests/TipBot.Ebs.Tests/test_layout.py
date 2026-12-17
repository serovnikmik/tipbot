from __future__ import annotations

import base64
import json
import tempfile
import time
import unittest
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import jwt
from fastapi.testclient import TestClient

from ebs.app import create_app
from ebs.config import ConfigurationError, Settings
from ebs.hub import TipBotHub
from ebs.layout import DEFAULT_LAYOUT, Layout

RAW_SECRET = b"layout-test-secret-that-is-not-a-real-secret"
ENCODED_SECRET = base64.b64encode(RAW_SECRET).decode("ascii")
CHANNEL_ID = "123456"
OTHER_CHANNEL_ID = "654321"
USER_ID = "7890"
CHANNEL_TOKEN = "layout-test-channel-token"
OTHER_CHANNEL_TOKEN = "other-layout-test-channel-token"


def make_token(
    *,
    secret: bytes = RAW_SECRET,
    exp: int | None = None,
    opaque_user_id: str = "U-layout-viewer",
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


def layout_message(revision: int = 1, **changes) -> dict:
    message = {
        "type": "layout",
        "x": 0.1,
        "y": 0.2,
        "width": 0.3,
        "height": 0.4,
        "revision": revision,
    }
    message.update(changes)
    return message


class RecordingPublisher:
    def __init__(self) -> None:
        self.published: list[tuple[str, Layout]] = []

    async def start(self) -> None:
        pass

    async def close(self) -> None:
        pass

    async def publish(self, channel_id: str, layout: Layout) -> None:
        self.published.append((channel_id, layout))


class FailingPublisher(RecordingPublisher):
    async def publish(self, channel_id: str, layout: Layout) -> None:
        raise RuntimeError("injected queue failure")


class LayoutApiTests(unittest.TestCase):
    def setUp(self) -> None:
        self.temp_dir = tempfile.TemporaryDirectory()
        channels_file = Path(self.temp_dir.name) / "channels.json"
        channels_file.write_text(
            json.dumps(
                {
                    "channels": {
                        CHANNEL_ID: CHANNEL_TOKEN,
                        OTHER_CHANNEL_ID: OTHER_CHANNEL_TOKEN,
                    }
                }
            ),
            encoding="utf-8",
        )
        self.settings = Settings(
            extension_secret=ENCODED_SECRET,
            channels_file=channels_file,
            request_timeout_seconds=0.08,
            result_ttl_seconds=60,
            extension_origin="https://layout-client.ext-twitch.tv",
        )
        self.publisher = RecordingPublisher()
        self.app = create_app(self.settings, pubsub_publisher=self.publisher)
        self.client = TestClient(self.app)

    def tearDown(self) -> None:
        self.client.close()
        self.temp_dir.cleanup()

    def _bot_connection(
        self, channel_id: str = CHANNEL_ID, token: str = CHANNEL_TOKEN
    ):
        return self.client.websocket_connect(
            "/ws/tipbot",
            headers={
                "X-Channel-Id": channel_id,
                "Authorization": "Bearer " + token,
            },
        )

    def _get_layout(self, token: str | None = None):
        return self.client.get("/api/layout", headers=bearer(token))

    def test_default_is_exact_and_no_store_for_linked_unlinked_and_anonymous(self) -> None:
        expected = {
            "type": "layout",
            "x": 40 / 1920,
            "y": 6 / 1080,
            "width": 112 / 1920,
            "height": 50 / 1080,
            "revision": 0,
        }
        tokens = [
            make_token(),
            make_token(user_id=None),
            make_token(opaque_user_id="A-anonymous", user_id=None),
            make_token(user_id="not-numeric"),
        ]
        for token in tokens:
            with self.subTest(token=token):
                response = self._get_layout(token)
                self.assertEqual(response.status_code, 200)
                self.assertEqual(response.json(), expected)
                self.assertEqual(response.headers["cache-control"], "no-store")

    def test_layout_access_does_not_weaken_status_or_tip_identity(self) -> None:
        for token in (
            make_token(user_id=None),
            make_token(opaque_user_id="A-anonymous", user_id=None),
        ):
            with self.subTest(token=token):
                self.assertEqual(self._get_layout(token).status_code, 200)
                self.assertEqual(
                    self.client.get("/api/status", headers=bearer(token)).status_code,
                    401,
                )
                response = self.client.post(
                    "/api/tip",
                    headers=bearer(token),
                    json={"requestId": "01234567-89ab-4def-8123-456789abcdef"},
                )
                self.assertEqual(response.status_code, 401)

    def test_layout_rejects_bad_signature_expiration_and_malformed_claims(self) -> None:
        missing_opaque = jwt.encode(
            {"exp": int(time.time()) + 300, "channel_id": CHANNEL_ID},
            RAW_SECRET,
            algorithm="HS256",
        )
        invalid_tokens = [
            make_token(secret=b"wrong-layout-secret"),
            make_token(exp=int(time.time()) - 1),
            missing_opaque,
            make_token(channel_id="not-numeric"),
            make_token(opaque_user_id="X-invalid"),
            make_token(opaque_user_id="U"),
        ]
        for token in invalid_tokens:
            with self.subTest(token=token):
                self.assertEqual(self._get_layout(token).status_code, 401)
        self.assertEqual(self.client.get("/api/layout").status_code, 401)

    def test_greater_revision_stores_and_broadcasts_and_disconnect_retains(self) -> None:
        message = layout_message(revision=7)
        with self._bot_connection() as bot:
            bot.send_text(json.dumps(message))
            response = self._get_layout()
            self.assertEqual(response.json(), message)
        self.assertEqual(self._get_layout().json(), message)
        self.assertEqual(len(self.publisher.published), 1)
        channel_id, published = self.publisher.published[0]
        self.assertEqual(channel_id, CHANNEL_ID)
        self.assertEqual(published.as_dict(), message)

    def test_new_connection_rebases_backward_clock_and_then_requires_candidate_growth(self) -> None:
        original = layout_message(revision=100)
        with self._bot_connection() as bot:
            bot.send_json(original)
            self.assertEqual(self._get_layout().json(), original)

        restarted_snapshot = layout_message(revision=50, x=0.25)
        expected = dict(restarted_snapshot, revision=101)
        with self._bot_connection() as bot:
            bot.send_json(restarted_snapshot)
            self.assertEqual(self._get_layout().json(), expected)
            self.assertEqual(len(self.publisher.published), 2)

            bot.send_json(restarted_snapshot)
            bot.send_json(layout_message(revision=50, x=0.5))
            bot.send_json(layout_message(revision=49, x=0.6))
            self.assertEqual(self._get_layout().json(), expected)
            self.assertEqual(len(self.publisher.published), 2)

            changed = layout_message(revision=51, x=0.75, width=0.2)
            bot.send_json(changed)
            self.assertEqual(
                self._get_layout().json(), dict(changed, revision=102)
            )
            self.assertEqual(len(self.publisher.published), 3)

    def test_same_identical_dedupes_and_stale_or_conflicting_revisions_ignore(self) -> None:
        original = layout_message(revision=10)
        with self._bot_connection() as bot:
            bot.send_json(original)
            bot.send_json(original)
            bot.send_json(layout_message(revision=9, x=0.8))
            bot.send_json(layout_message(revision=10, x=0.8))
            self.assertEqual(self._get_layout().json(), original)
        self.assertEqual(len(self.publisher.published), 1)

    def test_channel_isolation_and_payload_cannot_select_channel(self) -> None:
        other_message = layout_message(revision=3, x=0.5, width=0.2)
        with self._bot_connection(OTHER_CHANNEL_ID, OTHER_CHANNEL_TOKEN) as bot:
            bot.send_json(other_message)
            self.assertEqual(
                self._get_layout(make_token(channel_id=OTHER_CHANNEL_ID)).json(),
                other_message,
            )
            self.assertEqual(self._get_layout().json(), DEFAULT_LAYOUT.as_dict())

        with self._bot_connection() as bot:
            bot.send_json(layout_message(revision=4, channelId=OTHER_CHANNEL_ID))
            self.assertEqual(self._get_layout().json(), DEFAULT_LAYOUT.as_dict())

    def test_invalid_layout_fields_numbers_ranges_and_revisions_are_ignored(self) -> None:
        invalid = [
            None,
            [],
            {"type": "other"},
            layout_message(x=0.1, extra=True),
            {key: value for key, value in layout_message().items() if key != "x"},
        ]
        for field in ("x", "y", "width", "height"):
            for value in (True, False, "0.1", None, float("nan"), float("inf")):
                invalid.append(layout_message(**{field: value}))
        invalid.extend(
            [
                layout_message(x=-0.0001),
                layout_message(x=1.0001),
                layout_message(y=-0.0001),
                layout_message(y=1.0001),
                layout_message(width=0),
                layout_message(width=-0.1),
                layout_message(width=1.1),
                layout_message(height=0),
                layout_message(height=-0.1),
                layout_message(height=1.1),
                layout_message(x=0.8, width=0.20001),
                layout_message(y=0.8, height=0.20001),
                layout_message(revision=0),
                layout_message(revision=-1),
                layout_message(revision=1.0),
                layout_message(revision=True),
                layout_message(revision="1"),
                layout_message(revision=2**53),
            ]
        )
        with self._bot_connection() as bot:
            for index, message in enumerate(invalid):
                with self.subTest(index=index, message=message):
                    if isinstance(message, dict):
                        message["revision"] = message.get("revision", 1000 + index)
                    bot.send_text(json.dumps(message))
                    self.assertEqual(
                        self._get_layout().json(), DEFAULT_LAYOUT.as_dict()
                    )
            bot.send_text("x" * 4097)
            valid = layout_message(revision=2000)
            bot.send_json(valid)
            self.assertEqual(self._get_layout().json(), valid)
        self.assertEqual(len(self.publisher.published), 1)

    def test_giant_integer_layout_does_not_disconnect_or_break_pending_tip(self) -> None:
        with self._bot_connection() as bot:
            with ThreadPoolExecutor(max_workers=1) as pool:
                response_future = pool.submit(
                    self.client.post,
                    "/api/tip",
                    headers=bearer(),
                    json={"requestId": "01234567-89ab-4def-8123-456789abcdef"},
                )
                deadline = time.monotonic() + 1.0
                while (
                    not self.app.state.hub._pending_by_request
                    and time.monotonic() < deadline
                ):
                    time.sleep(0.005)
                self.assertTrue(self.app.state.hub._pending_by_request)

                bot.send_text(json.dumps(layout_message(revision=1, x=10**400)))
                bot.send_json(
                    {
                        "type": "tip_result",
                        "requestId": "01234567-89ab-4def-8123-456789abcdef",
                        "outcome": "success",
                    }
                )
                response = response_future.result(timeout=1.0)

            self.assertEqual(response.status_code, 200)
            self.assertEqual(response.json()["outcome"], "success")
            self.assertTrue(self.app.state.hub.is_online(CHANNEL_ID))
            self.assertEqual(self._get_layout().json(), DEFAULT_LAYOUT.as_dict())

    def test_pubsub_queue_failure_does_not_change_get_state(self) -> None:
        failing = FailingPublisher()
        app = create_app(self.settings, pubsub_publisher=failing)
        with TestClient(app) as client:
            with client.websocket_connect(
                "/ws/tipbot",
                headers={
                    "X-Channel-Id": CHANNEL_ID,
                    "Authorization": "Bearer " + CHANNEL_TOKEN,
                },
            ) as bot:
                message = layout_message(revision=12)
                bot.send_json(message)
                response = client.get("/api/layout", headers=bearer())
                self.assertEqual(response.status_code, 200)
                self.assertEqual(response.json(), message)

    def test_new_application_starts_from_default_until_new_snapshot(self) -> None:
        message = layout_message(revision=20)
        with self._bot_connection() as bot:
            bot.send_json(message)
            self.assertEqual(self._get_layout().json(), message)

        restarted = create_app(self.settings, pubsub_publisher=RecordingPublisher())
        with TestClient(restarted) as client:
            response = client.get("/api/layout", headers=bearer())
            self.assertEqual(response.json(), DEFAULT_LAYOUT.as_dict())
            with client.websocket_connect(
                "/ws/tipbot",
                headers={
                    "X-Channel-Id": CHANNEL_ID,
                    "Authorization": "Bearer " + CHANNEL_TOKEN,
                },
            ) as bot:
                snapshot = layout_message(revision=20, x=0.25)
                bot.send_json(snapshot)
                self.assertEqual(
                    client.get("/api/layout", headers=bearer()).json(), snapshot
                )

    def test_client_id_is_server_derived_and_override_must_match(self) -> None:
        self.assertEqual(
            self.settings.resolved_extension_client_id(), "layout-client"
        )
        matching = Settings(
            extension_secret=ENCODED_SECRET,
            channels_file=self.settings.channels_file,
            extension_origin=self.settings.extension_origin,
            extension_client_id="layout-client",
        )
        self.assertEqual(matching.resolved_extension_client_id(), "layout-client")
        mismatch = Settings(
            extension_secret=ENCODED_SECRET,
            channels_file=self.settings.channels_file,
            extension_origin=self.settings.extension_origin,
            extension_client_id="attacker-client",
        )
        with self.assertRaises(ConfigurationError):
            mismatch.resolved_extension_client_id()


class FakeConnection:
    def __init__(self) -> None:
        self.closed = False

    async def close(self, code: int, reason: str) -> None:
        self.closed = True


class LayoutHubTests(unittest.IsolatedAsyncioTestCase):
    async def test_replaced_connection_cannot_change_layout(self) -> None:
        hub = TipBotHub()
        stale = FakeConnection()
        current = FakeConnection()
        await hub.register(CHANNEL_ID, stale)
        await hub.register(CHANNEL_ID, current)
        self.assertTrue(stale.closed)

        accepted = await hub.receive_layout(
            CHANNEL_ID, stale, Layout(0.1, 0.2, 0.3, 0.4, 5)
        )
        self.assertIsNone(accepted)
        self.assertEqual(hub.layout_for(CHANNEL_ID), DEFAULT_LAYOUT)

        replacement = Layout(0.1, 0.2, 0.3, 0.4, 5)
        self.assertEqual(
            await hub.receive_layout(CHANNEL_ID, current, replacement), replacement
        )
        self.assertEqual(hub.layout_for(CHANNEL_ID), replacement)

    async def test_previously_authoritative_replaced_socket_cannot_update(self) -> None:
        hub = TipBotHub()
        stale = FakeConnection()
        current = FakeConnection()
        await hub.register(CHANNEL_ID, stale)
        original = Layout(0.1, 0.2, 0.3, 0.4, 80)
        self.assertEqual(
            await hub.receive_layout(CHANNEL_ID, stale, original), original
        )

        await hub.register(CHANNEL_ID, current)
        self.assertIsNone(
            await hub.receive_layout(
                CHANNEL_ID, stale, Layout(0.5, 0.2, 0.3, 0.4, 81)
            )
        )
        self.assertEqual(hub.layout_for(CHANNEL_ID), original)

        rebased = Layout(0.5, 0.2, 0.3, 0.4, 4)
        accepted = await hub.receive_layout(CHANNEL_ID, current, rebased)
        self.assertEqual(accepted.revision, 81)
        self.assertEqual(hub.layout_for(CHANNEL_ID), accepted)


if __name__ == "__main__":
    unittest.main()
