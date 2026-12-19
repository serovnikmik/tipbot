#!/usr/bin/env python3
"""Exercise patch_live_admin_grant.py only against a disposable fixture."""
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
import patch_live_admin_grant as patcher  # noqa: E402


def old_source() -> str:
    return base64.b64encode(b"old disposable admin fixture source").decode("ascii")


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
        raise AssertionError("historical admin-grant patch did not refuse the current v2.0.8 import")
    finally:
        pin_legacy_import()


def main() -> None:
    pin_legacy_import()
    refuse_current_import()
    imported = patcher.central_patch.decode_sb(patcher.central_patch.IMPORT.read_bytes())
    imported_actions = imported["data"]["actions"]
    imported_commands = imported["data"]["commands"]
    assert len(imported_actions) == 9 and len(imported_commands) == 5
    imported_admin = next(a for a in imported_actions if a["id"] == patcher.ADMIN_ACTION_ID)
    imported_command = next(c for c in imported_commands if c["id"] == patcher.ADMIN_COMMAND_ID)
    actions = [copy.deepcopy(a) for a in imported_actions if a["id"] != patcher.ADMIN_ACTION_ID]
    commands = [copy.deepcopy(c) for c in imported_commands if c["id"] != patcher.ADMIN_COMMAND_ID]
    commands.append({
        "id": "fixture-da-command", "name": "!da_connect", "command": "!da_connect",
        "enabled": True, "permittedGroups": ["Broadcaster"], "custom": {"preserve": True},
    })
    command_document = {
        "version": 24, "commands": commands,
        "fixtureRootSetting": {"preserve": ["all", "values"]},
    }
    for action in actions:
        if action["name"] in ("TipBot Chat Message", "TipBot Donation", "TipBot Startup"):
            action["triggers"] = [{
                "id": "fixture-host-" + action["name"], "type": 999,
                "enabled": True, "payload": {"preserve": True},
            }]
        if action["name"] in ("TipBot Outbox Retry", "TipBot Online Backup"):
            action["triggers"] = [{"id": "fixture-timer-" + action["name"], "type": 888, "enabled": True}]
        if action["name"] == "TipBot Code" or action["name"] in patcher.central_patch.WRAPPERS:
            action["subActions"][0]["byteCode"] = old_source()
    actions.append({
        "id": "fixture-da-action", "name": "-- DonationAlerts Code", "queue": "fixture-da-queue",
        "enabled": True, "triggers": [{"id": "fixture-da-trigger", "type": 777}],
        "subActions": [{"id": "fixture-da-code", "type": 99999, "byteCode": old_source(),
                        "references": ["fixture-da-reference.dll"]}],
        "custom": {"preserve": True},
    })
    action_document = {
        "version": 24, "actions": actions,
        "queues": copy.deepcopy(imported["data"]["queues"]) + [{"id": "fixture-da-queue", "blocking": False}],
        "timers": [{"id": "fixture-root-timer", "interval": 30}],
        "fixtureRootSetting": {"preserve": True},
    }
    original_actions = copy.deepcopy(action_document)
    original_commands = copy.deepcopy(command_document)

    with tempfile.TemporaryDirectory(prefix="admin-grant-fixture-", dir=ROOT / "tools") as directory:
        root = Path(directory)
        actions_path = root / "actions.json"
        commands_path = root / "commands.json"
        for path, value in ((actions_path, action_document), (commands_path, command_document)):
            path.write_bytes(codecs.BOM_UTF8 + json.dumps(
                value, ensure_ascii=False, separators=(",", ":")).encode("utf-8"))
        original_action_bytes = actions_path.read_bytes()
        original_command_bytes = commands_path.read_bytes()
        patcher.ACTIONS = actions_path
        patcher.COMMANDS = commands_path
        patcher.HOST_LOCK = root / "closed-host.lock"

        # A lock is refused by the real guard before import validation or any write.
        patcher.HOST_LOCK.touch()
        try:
            with contextlib.redirect_stdout(io.StringIO()):
                patcher.main()
        except SystemExit as exc:
            assert "host lock exists" in str(exc)
        else:
            raise AssertionError("open/locked host fixture was not refused")
        assert actions_path.read_bytes() == original_action_bytes
        assert commands_path.read_bytes() == original_command_bytes
        assert not list(root.glob("*.bak"))
        patcher.HOST_LOCK.unlink()

        closed_checks = []
        patcher.ensure_host_closed = lambda: closed_checks.append(True)
        with contextlib.redirect_stdout(io.StringIO()):
            patcher.main()
        verified_actions = json.loads(actions_path.read_bytes().decode("utf-8-sig"))
        verified_commands = json.loads(commands_path.read_bytes().decode("utf-8-sig"))
        assert actions_path.read_bytes().startswith(codecs.BOM_UTF8)
        assert commands_path.read_bytes().startswith(codecs.BOM_UTF8)

        expected_actions = copy.deepcopy(original_actions)
        for action in expected_actions["actions"]:
            if action["name"] == "TipBot Code":
                source = next(a for a in imported_actions if a["name"] == "TipBot Code")
                action["subActions"][0]["byteCode"] = source["subActions"][0]["byteCode"]
                action["subActions"][0]["references"] = copy.deepcopy(source["subActions"][0]["references"])
            elif action["name"] in patcher.central_patch.WRAPPERS:
                source = next(a for a in imported_actions if a["name"] == action["name"])
                action["subActions"][0]["byteCode"] = source["subActions"][0]["byteCode"]
        balance_index = next(i for i, a in enumerate(expected_actions["actions"])
                             if a["name"] == "TipBot Balance Command")
        expected_actions["actions"].insert(balance_index + 1, copy.deepcopy(imported_admin))
        assert verified_actions == expected_actions, "mutation outside approved code/admin action fields"
        expected_commands = copy.deepcopy(original_commands)
        expected_commands["commands"].append(copy.deepcopy(imported_command))
        assert verified_commands == expected_commands, "mutation outside the one admin command"
        assert len(closed_checks) == 2
        assert verified_admin(verified_actions)["triggers"] == patcher.expected_admin_trigger()
        assert verified_command(verified_commands)["location"] == 0
        assert verified_command(verified_commands)["permittedGroups"] == ["Broadcaster", "Moderator"]

        action_backups = list(root.glob("actions.json.pre-tipbot-admin-grant-*.bak"))
        command_backups = list(root.glob("commands.json.pre-tipbot-admin-grant-*.bak"))
        assert len(action_backups) == len(command_backups) == 1
        assert action_backups[0].read_bytes() == original_action_bytes
        assert command_backups[0].read_bytes() == original_command_bytes

        # Re-running changes no semantics, preserves exactly one admin pair, and backs up current bytes.
        second_action_bytes = actions_path.read_bytes()
        second_command_bytes = commands_path.read_bytes()
        with contextlib.redirect_stdout(io.StringIO()):
            patcher.main()
        assert json.loads(actions_path.read_bytes().decode("utf-8-sig")) == expected_actions
        assert json.loads(commands_path.read_bytes().decode("utf-8-sig")) == expected_commands
        assert len(closed_checks) == 4
        assert sum(a["id"] == patcher.ADMIN_ACTION_ID for a in expected_actions["actions"]) == 1
        assert sum(c["id"] == patcher.ADMIN_COMMAND_ID for c in expected_commands["commands"]) == 1
        action_backups = sorted(root.glob("actions.json.pre-tipbot-admin-grant-*.bak"))
        command_backups = sorted(root.glob("commands.json.pre-tipbot-admin-grant-*.bak"))
        assert len(action_backups) == len(command_backups) == 2
        assert action_backups[-1].read_bytes() == second_action_bytes
        assert command_backups[-1].read_bytes() == second_command_bytes

        # A wrong existing deterministic ID refuses before either file is written or backed up.
        mismatch = json.loads(commands_path.read_bytes().decode("utf-8-sig"))
        next(c for c in mismatch["commands"] if c["name"] == "TipBot !скокатипов")["id"] = "wrong-fixture-id"
        commands_path.write_bytes(codecs.BOM_UTF8 + json.dumps(mismatch, ensure_ascii=False).encode("utf-8"))
        before_refusal_actions = actions_path.read_bytes()
        before_refusal_commands = commands_path.read_bytes()
        try:
            with contextlib.redirect_stdout(io.StringIO()):
                patcher.main()
        except SystemExit as exc:
            assert "wrong deterministic ID/name" in str(exc)
        else:
            raise AssertionError("wrong deterministic command ID was not refused")
        assert actions_path.read_bytes() == before_refusal_actions
        assert commands_path.read_bytes() == before_refusal_commands
        assert len(list(root.glob("actions.json.pre-tipbot-admin-grant-*.bak"))) == 2
        assert len(list(root.glob("commands.json.pre-tipbot-admin-grant-*.bak"))) == 2

    print("Disposable pinned-v2.0.7 admin-grant live-patch fixture: PASS; current v2.0.8 import refused")
    print("Closed/locked host refused before writes; two closed-host checks on each successful run: OK")
    print("Central + seven existing wrappers updated; exactly one admin action/command/type-401 trigger added")
    print("Basic/Start, native Allow Broadcaster+Moderator, no permitted users, TipBot State queue: OK")
    print("All unrelated actions/commands/triggers/timers/queues/DonationAlerts settings preserved")
    print("Byte-exact backups, atomic BOM writes, full post-write comparison and idempotency: OK")
    print("Wrong current deterministic ID refused before writes: OK")


def verified_admin(document: dict) -> dict:
    matches = [a for a in document["actions"] if a["id"] == patcher.ADMIN_ACTION_ID]
    assert len(matches) == 1
    return matches[0]


def verified_command(document: dict) -> dict:
    matches = [c for c in document["commands"] if c["id"] == patcher.ADMIN_COMMAND_ID]
    assert len(matches) == 1
    return matches[0]


if __name__ == "__main__":
    main()
