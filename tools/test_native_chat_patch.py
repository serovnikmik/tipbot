#!/usr/bin/env python3
"""Exercise patch_live_native_chat.py only against a disposable 13-action fixture."""
from __future__ import annotations

import base64
import codecs
import contextlib
import copy
import io
import json
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))
import patch_live_native_chat as patcher  # noqa: E402


def old_source() -> str:
    return base64.b64encode(b"old disposable native-chat fixture source").decode("ascii")


def pin_legacy_import() -> None:
    patcher.central_patch.IMPORT = ROOT / "tools" / "fixtures" / "v2.0.7" / "tipbot.sb"
    patcher.central_patch.IMPORT_SHA256 = ROOT / "tools" / "fixtures" / "v2.0.7" / "tipbot.sb.sha256"


def refuse_current_import() -> None:
    patcher.central_patch.IMPORT = ROOT / "streamerbot" / "tipbot.sb"
    patcher.central_patch.IMPORT_SHA256 = ROOT / "streamerbot" / "tipbot.sb.sha256"
    try:
        patcher.load_latest_import()
    except SystemExit as exc:
        assert "legacy v2.0.7 tipbot.sb must contain exactly 9 deterministic actions and 5 commands" in str(exc)
    else:
        raise AssertionError("historical native-chat patch did not refuse the current v2.0.8 import")
    finally:
        pin_legacy_import()


def unrelated_action(index: int) -> dict:
    subactions = [{
        "id": f"fixture-unrelated-code-{index}", "type": 99999,
        "byteCode": old_source(), "references": ["fixture.dll"],
    }]
    if index == 1:
        # Model the confirmed pre-existing native DonationAlerts response. It is
        # unrelated to TipBot and must survive byte-for-byte semantically.
        subactions.append({
            "text": "existing DA response", "pin": False, "pinToStreamEnd": False,
            "useBot": True, "fallback": True, "id": "fixture-existing-da-type10",
            "weight": 0.0, "type": 10, "parentId": None, "enabled": True, "index": 1,
        })
    return {
        "id": f"fixture-unrelated-{index}",
        "name": "-- DonationAlerts Code" if index == 1 else f"Fixture Unrelated {index}",
        "queue": "fixture-other-queue", "enabled": True,
        "triggers": ([{"id": f"fixture-unrelated-trigger-{index}", "type": 777,
                       "enabled": True, "payload": {"preserve": index}}] if index <= 3 else []),
        "subActions": subactions,
        "custom": {"preserve": ["all", index]},
    }


def main() -> None:
    pin_legacy_import()
    refuse_current_import()
    imported = patcher.central_patch.decode_sb(patcher.central_patch.IMPORT.read_bytes())
    imported_actions = imported["data"]["actions"]
    assert len(imported_actions) == 9 and len(imported["data"]["commands"]) == 5
    actions = copy.deepcopy(imported_actions)
    for action in actions:
        if action["name"] in patcher.central_patch.REQUIRED_HOST_TRIGGERS:
            action["triggers"] = [{
                "id": "fixture-host-" + action["name"], "type": 999,
                "enabled": True, "payload": {"preserve": True},
            }]
        if action["name"] in ("TipBot Outbox Retry", "TipBot Online Backup"):
            action["triggers"] = [{
                "id": "fixture-timer-" + action["name"], "type": 888,
                "enabled": True, "interval": {"preserve": True},
            }]
        action["subActions"] = [action["subActions"][0]]
        action["subActions"][0]["byteCode"] = old_source()
        action["liveMetadata"] = {"preserve": action["name"]}
    actions.extend(unrelated_action(index) for index in range(1, 5))
    assert len(actions) == 13
    assert sum(len(a["triggers"]) for a in actions) == 13

    document = {
        "version": 24, "actions": actions,
        "queues": copy.deepcopy(imported["data"]["queues"]) + [
            {"id": "fixture-other-queue", "blocking": False, "custom": {"preserve": True}}],
        "timers": [{"id": "fixture-root-timer", "interval": 30, "custom": {"preserve": True}}],
        "fixtureRootSetting": {"preserve": ["every", "current", "value"]},
    }
    original = copy.deepcopy(document)
    command_document = {
        "version": 24, "commands": copy.deepcopy(imported["data"]["commands"]),
        "fixtureRootSetting": {"preserve": True},
    }

    with tempfile.TemporaryDirectory(prefix="native-chat-fixture-", dir=ROOT / "tools") as directory:
        root = Path(directory)
        actions_path = root / "actions.json"
        commands_path = root / "commands.json"
        settings_path = root / "settings.json"
        actions_path.write_bytes(codecs.BOM_UTF8 + json.dumps(
            document, ensure_ascii=False, separators=(",", ":")).encode("utf-8"))
        commands_path.write_bytes(codecs.BOM_UTF8 + json.dumps(
            command_document, ensure_ascii=False, separators=(",", ":")).encode("utf-8"))
        settings_path.write_bytes(b'{"targetCurrency":"RUB","liveSetting":"preserve"}')
        original_bytes = actions_path.read_bytes()
        commands_bytes = commands_path.read_bytes()
        settings_bytes = settings_path.read_bytes()
        patcher.ACTIONS = actions_path
        patcher.HOST_LOCK = root / "closed-host.lock"

        patcher.HOST_LOCK.touch()
        try:
            with contextlib.redirect_stdout(io.StringIO()):
                patcher.main()
        except SystemExit as exc:
            assert "host lock exists" in str(exc)
        else:
            raise AssertionError("open/locked host fixture was not refused")
        assert actions_path.read_bytes() == original_bytes and not list(root.glob("*.bak"))
        patcher.HOST_LOCK.unlink()

        closed_checks = []
        patcher.ensure_host_closed = lambda: closed_checks.append(True)
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            patcher.main()
        verified = json.loads(actions_path.read_bytes().decode("utf-8-sig"))
        assert actions_path.read_bytes().startswith(codecs.BOM_UTF8)
        assert commands_path.read_bytes() == commands_bytes
        assert settings_path.read_bytes() == settings_bytes

        expected = copy.deepcopy(original)
        for action in expected["actions"]:
            source = next((a for a in imported_actions if a["name"] == action["name"]), None)
            if source is None:
                continue
            if action["name"] == "TipBot Code":
                action["subActions"][0]["byteCode"] = source["subActions"][0]["byteCode"]
                action["subActions"][0]["references"] = copy.deepcopy(source["subActions"][0]["references"])
            elif action["name"] in patcher.central_patch.CURRENT_WRAPPERS:
                action["subActions"][0]["byteCode"] = source["subActions"][0]["byteCode"]
                if action["name"] in patcher.RESPONSE_ACTIONS:
                    action["subActions"] = [action["subActions"][0]] + copy.deepcopy(source["subActions"][1:])
        assert verified == expected, "mutation outside central/wrappers and three native response tails"
        assert len(verified["actions"]) == 13
        assert sum(len(a["triggers"]) for a in verified["actions"]) == 13
        tipbot_responses = []
        for action in verified["actions"]:
            if action["name"] in patcher.central_patch.CURRENT_WRAPPERS:
                native = [s for s in action["subActions"] if s.get("type") == 10]
                if action["name"] in patcher.RESPONSE_ACTIONS:
                    assert len(native) == 1
                    assert action["subActions"][1] == patcher.native_response_guard(action["name"])
                    response = native[0]
                    assert response["text"] == "%tipBotResponse%"
                    assert response["useBot"] is True and response["fallback"] is False
                    assert response["pin"] is False and response["pinToStreamEnd"] is False
                    assert response["index"] == 2 and action["subActions"][1]["index"] == 1
                    tipbot_responses.append(response)
                else:
                    assert not native and len(action["subActions"]) == 1
        assert len(tipbot_responses) == 3
        unrelated_da = next(a for a in verified["actions"] if a["name"] == "-- DonationAlerts Code")
        assert unrelated_da["subActions"][1]["text"] == "existing DA response"
        assert len(closed_checks) == 2
        assert "current 13-action/13-trigger profile" in output.getvalue()
        backups = list(root.glob("actions.json.pre-tipbot-native-chat-*.bak"))
        assert len(backups) == 1 and backups[0].read_bytes() == original_bytes

        second_bytes = actions_path.read_bytes()
        with contextlib.redirect_stdout(io.StringIO()):
            patcher.main()
        assert json.loads(actions_path.read_bytes().decode("utf-8-sig")) == expected
        assert commands_path.read_bytes() == commands_bytes
        assert settings_path.read_bytes() == settings_bytes
        assert len(closed_checks) == 4
        backups = sorted(root.glob("actions.json.pre-tipbot-native-chat-*.bak"))
        assert len(backups) == 2 and backups[-1].read_bytes() == second_bytes

        mismatch = copy.deepcopy(expected)
        next(a for a in mismatch["actions"] if a["name"] == "TipBot Tip Command")["id"] = "wrong-fixture-id"
        actions_path.write_bytes(codecs.BOM_UTF8 + json.dumps(mismatch, ensure_ascii=False).encode("utf-8"))
        before_refusal = actions_path.read_bytes()
        try:
            with contextlib.redirect_stdout(io.StringIO()):
                patcher.main()
        except SystemExit as exc:
            assert "wrong deterministic ID/name" in str(exc)
        else:
            raise AssertionError("wrong current deterministic ID was not refused")
        assert actions_path.read_bytes() == before_refusal
        assert len(list(root.glob("actions.json.pre-tipbot-native-chat-*.bak"))) == 2

        wrong_count = copy.deepcopy(expected)
        wrong_count["actions"].pop()
        actions_path.write_bytes(codecs.BOM_UTF8 + json.dumps(wrong_count, ensure_ascii=False).encode("utf-8"))
        before_refusal = actions_path.read_bytes()
        try:
            with contextlib.redirect_stdout(io.StringIO()):
                patcher.main()
        except SystemExit as exc:
            assert "exactly 13 actions" in str(exc)
        else:
            raise AssertionError("wrong current action count was not refused")
        assert actions_path.read_bytes() == before_refusal
        assert commands_path.read_bytes() == commands_bytes
        assert settings_path.read_bytes() == settings_bytes
        assert len(list(root.glob("actions.json.pre-tipbot-native-chat-*.bak"))) == 2

    print("Disposable pinned-v2.0.7 native-chat fixture: PASS; current v2.0.8 import refused")
    print("13 actions/13 triggers verified; central + eight wrappers and exactly three native responses updated")
    print("Exact type-10 fields/indexes and null/empty If-Break guards verified; other TipBot actions code-only")
    print("Existing DA native response, commands/settings/triggers/timers/queues and unrelated fields preserved")
    print("Locked-host/wrong-ID/wrong-count refusal, byte backups, atomic BOM writes and idempotency: OK")


if __name__ == "__main__":
    main()
