#!/usr/bin/env python3
"""Exercise the historical central+wrapper patch on a pinned 13-action v2.0.7 fixture."""
from __future__ import annotations

import base64
import codecs
import contextlib
import copy
import hashlib
import io
import json
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))
import patch_live_central_reflection as patcher  # noqa: E402
from native_chat_schema import LEGACY_RESPONSE_ACTIONS as RESPONSE_ACTIONS, native_chat_response, native_response_guard  # noqa: E402


def assert_native_response_tails(actions: list[dict]) -> None:
    response_actions = [action for action in actions if action["name"] in RESPONSE_ACTIONS]
    assert len(response_actions) == 3
    for action in response_actions:
        assert action["subActions"][1:] == [
            native_response_guard(action["name"]), native_chat_response(action["name"])]


def old_source() -> str:
    return base64.b64encode(b"old disposable central fixture source").decode("ascii")


def pin_legacy_import() -> None:
    patcher.IMPORT = ROOT / "tools" / "fixtures" / "v2.0.7" / "tipbot.sb"
    patcher.IMPORT_SHA256 = ROOT / "tools" / "fixtures" / "v2.0.7" / "tipbot.sb.sha256"


def refuse_current_import() -> None:
    patcher.IMPORT = ROOT / "streamerbot" / "tipbot.sb"
    patcher.IMPORT_SHA256 = ROOT / "streamerbot" / "tipbot.sb.sha256"
    try:
        patcher.load_new_code()
    except SystemExit as exc:
        assert "legacy v2.0.7 tipbot.sb must contain exactly 9 deterministic actions and 5 commands" in str(exc)
    else:
        raise AssertionError("historical central patch did not refuse the current v2.0.8 import")
    finally:
        pin_legacy_import()


def unrelated_action(index: int, with_trigger: bool = True) -> dict:
    return {
        "id": f"fixture-unrelated-{index}", "name": f"Fixture Unrelated {index}",
        "queue": "fixture-other-queue", "enabled": True,
        "triggers": ([{"id": f"fixture-unrelated-trigger-{index}", "type": 777,
                       "enabled": True, "payload": {"preserve": index}}] if with_trigger else []),
        "subActions": [{"id": f"fixture-unrelated-code-{index}", "type": 99999,
                        "byteCode": old_source(), "references": ["fixture.dll"]}] + ([{
                            "id": "fixture-existing-da-native-response", "type": 10,
                            "text": "existing DA response", "useBot": False,
                            "custom": {"preserve": True},
                        }] if index == 1 else []),
        "custom": {"preserve": ["all", index]},
    }


def main() -> None:
    pin_legacy_import()
    refuse_current_import()
    import_bytes = patcher.IMPORT.read_bytes()
    checksum_fields = patcher.IMPORT_SHA256.read_text(encoding="ascii").strip().split()
    assert checksum_fields == [hashlib.sha256(import_bytes).hexdigest(), "tipbot.sb"]
    imported = patcher.decode_sb(import_bytes)
    imported_actions = imported["data"]["actions"]
    assert len(imported_actions) == 9 and len(patcher.CURRENT_WRAPPERS) == 8
    assert len(imported["data"]["commands"]) == 5
    actions = copy.deepcopy(imported_actions)

    for action in actions:
        if action["name"] in patcher.REQUIRED_HOST_TRIGGERS:
            action["triggers"] = [{
                "id": "fixture-host-" + action["name"], "type": 999,
                "enabled": True, "payload": {"preserve": True},
            }]
        if action["name"] in ("TipBot Outbox Retry", "TipBot Online Backup"):
            action["triggers"] = [{"id": "fixture-timer-" + action["name"], "type": 888,
                                   "enabled": True, "interval": {"preserve": True}}]
        if action["name"] == "TipBot Code" or action["name"] in patcher.CURRENT_WRAPPERS:
            action["subActions"][0]["byteCode"] = old_source()
        if action["name"] == "TipBot Admin Grant":
            action["liveAdminMetadata"] = {"preserve": True, "operatorNote": "current profile"}
    # Clean historical production shape left after both diagnostics are removed:
    # nine TipBot actions plus four unrelated production actions, with no diagnostic objects.
    actions.extend(unrelated_action(index, index < 4) for index in range(1, 5))
    assert len(actions) == 13
    assert sum(len(action["triggers"]) for action in actions) == 13
    assert not any(action["name"] in ("TipBot Direct Helix Diagnostic", "TipBot DA Rendering Diagnostic")
                   for action in actions)
    assert_native_response_tails(actions)

    document = {
        "version": 24, "actions": actions,
        "queues": copy.deepcopy(imported["data"]["queues"]) + [
            {"id": "fixture-other-queue", "blocking": False, "custom": {"preserve": True}}],
        "timers": [{"id": "fixture-root-timer", "interval": 30, "custom": {"preserve": True}}],
        "fixtureRootSetting": {"preserve": ["every", "current", "value"]},
    }
    original = copy.deepcopy(document)
    commands = copy.deepcopy(imported["data"]["commands"])
    admin_command = next(c for c in commands if c["name"] == "TipBot !датьтипы")
    admin_command["userCooldown"] = 42
    admin_command["liveMetadata"] = {"preserve": True}
    commands.append({"id": "fixture-da-command", "name": "!da_connect", "command": "!da_connect",
                     "enabled": True, "permittedGroups": ["Broadcaster"]})
    command_document = {"version": 24, "commands": commands,
                        "fixtureRootSetting": {"preserve": True}}

    with tempfile.TemporaryDirectory(prefix="central-reflection-fixture-", dir=ROOT / "tools") as directory:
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
        assert actions_path.read_bytes() == original_bytes
        assert not list(root.glob("*.bak"))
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
            if action["name"] == "TipBot Code":
                source = next(a for a in imported_actions if a["name"] == action["name"])
                action["subActions"][0]["byteCode"] = source["subActions"][0]["byteCode"]
                action["subActions"][0]["references"] = copy.deepcopy(source["subActions"][0]["references"])
            elif action["name"] in patcher.CURRENT_WRAPPERS:
                source = next(a for a in imported_actions if a["name"] == action["name"])
                action["subActions"][0]["byteCode"] = source["subActions"][0]["byteCode"]
        assert verified == expected, "mutation outside central and eight wrapper code fields"
        assert_native_response_tails(verified["actions"])
        assert len(verified["actions"]) == 13
        assert sum(len(a["triggers"]) for a in verified["actions"]) == 13
        assert not any(action["name"] in ("TipBot Direct Helix Diagnostic", "TipBot DA Rendering Diagnostic")
                       for action in verified["actions"])
        assert next(a for a in verified["actions"] if a["name"] == "TipBot Admin Grant")[
            "liveAdminMetadata"] == {"preserve": True, "operatorNote": "current profile"}
        assert len(closed_checks) == 2
        for text in ("deterministic actions verified: 9/9", "verified after write: 8/8",
                     "Actions preserved: 13", "triggers preserved: 13"):
            assert text in output.getvalue()
        backups = list(root.glob("actions.json.pre-tipbot-central-reflection-*.bak"))
        assert len(backups) == 1 and backups[0].read_bytes() == original_bytes

        second_bytes = actions_path.read_bytes()
        with contextlib.redirect_stdout(io.StringIO()):
            patcher.main()
        assert json.loads(actions_path.read_bytes().decode("utf-8-sig")) == expected
        assert commands_path.read_bytes() == commands_bytes
        assert settings_path.read_bytes() == settings_bytes
        assert len(closed_checks) == 4
        backups = sorted(root.glob("actions.json.pre-tipbot-central-reflection-*.bak"))
        assert len(backups) == 2 and backups[-1].read_bytes() == second_bytes

        mismatch = json.loads(actions_path.read_bytes().decode("utf-8-sig"))
        next(a for a in mismatch["actions"] if a["name"] == "TipBot Admin Grant")["id"] = "wrong-fixture-id"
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
        assert commands_path.read_bytes() == commands_bytes
        assert settings_path.read_bytes() == settings_bytes
        assert len(list(root.glob("actions.json.pre-tipbot-central-reflection-*.bak"))) == 2

    print("Disposable pinned-v2.0.7 central+wrapper fixture: PASS; current v2.0.8 import refused")
    print("Pinned tipbot.sb SHA256 verified; nine deterministic TipBot actions found in 13 live actions")
    print("Central plus all eight wrappers updated; admin action/command metadata preserved")
    print("Clean production profile contains no diagnostic actions/commands/triggers")
    print("Native type-10 response subactions and empty guards preserved byte-for-byte")
    print("13 actions, 13 triggers, queues, timers, commands.json and settings preserved")
    print("Locked-host/wrong-ID refusal, byte backups, atomic BOM writes and idempotency: OK")


if __name__ == "__main__":
    main()
