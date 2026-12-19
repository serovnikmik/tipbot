#!/usr/bin/env python3
"""Exercise the combined command/chat patch only on a disposable local fixture."""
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
import patch_live_commands_and_chat as patcher  # noqa: E402


def old_source() -> str:
    return base64.b64encode(b"old disposable fixture source").decode("ascii")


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
        raise AssertionError("historical command/chat patch did not refuse the current v2.0.8 import")
    finally:
        pin_legacy_import()


def main() -> None:
    pin_legacy_import()
    refuse_current_import()
    imported = patcher.central_patch.decode_sb(patcher.central_patch.IMPORT.read_bytes())
    imported_actions = imported["data"]["actions"]
    imported_commands = imported["data"]["commands"]
    assert len(imported_actions) == 9 and len(imported_commands) == 5
    actions = copy.deepcopy(imported_actions)
    commands = copy.deepcopy(imported_commands)

    old_tip_command = next(c for c in commands if c["id"] == patcher.TIP_COMMANDS[0][1])
    old_tip_command["command"] = patcher.OLD_TIP_ALIASES
    commands = [c for c in commands if c["id"] not in patcher.NEW_COMMAND_IDS]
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
        if action["name"] == "TipBot Tip Command":
            action["triggers"] = [patcher.expected_tip_triggers()[0]]
        if action["name"] == "TipBot Code" or action["name"] in patcher.WRAPPERS:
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

    with tempfile.TemporaryDirectory(prefix="commands-chat-fixture-", dir=ROOT / "tools") as directory:
        root = Path(directory)
        actions_path = root / "actions.json"
        commands_path = root / "commands.json"
        for path, document in ((actions_path, action_document), (commands_path, command_document)):
            path.write_bytes(codecs.BOM_UTF8 + json.dumps(
                document, ensure_ascii=False, separators=(",", ":")).encode("utf-8"))
        original_action_bytes = actions_path.read_bytes()
        original_command_bytes = commands_path.read_bytes()

        # The fixture never invokes the real process guard or either fixed live path.
        patcher.ACTIONS = actions_path
        patcher.COMMANDS = commands_path
        patcher.HOST_LOCK = root / "closed-host.lock"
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
            elif action["name"] in patcher.WRAPPERS:
                source = next(a for a in imported_actions if a["name"] == action["name"])
                action["subActions"][0]["byteCode"] = source["subActions"][0]["byteCode"]
                if action["name"] == "TipBot Tip Command":
                    action["triggers"] = copy.deepcopy(source["triggers"])
        assert verified_actions == expected_actions, "mutation outside approved action/code fields"

        expected_commands = copy.deepcopy(original_commands)
        expected_list = []
        for command in expected_commands["commands"]:
            if command["id"] == patcher.TIP_COMMANDS[0][1]:
                command["command"] = "!tip"
                expected_list.append(command)
                expected_list.extend(copy.deepcopy(c) for c in imported_commands if c["id"] in patcher.NEW_COMMAND_IDS)
            else:
                expected_list.append(command)
        expected_commands["commands"] = expected_list
        assert verified_commands == expected_commands, "mutation outside the three tip commands"
        assert next(c for c in expected_list if c["name"] == "TipBot !скокатипов")["command"] == "!скокатипов"
        assert len(closed_checks) == 2

        action_backups = list(root.glob("actions.json.pre-tipbot-commands-chat-*.bak"))
        command_backups = list(root.glob("commands.json.pre-tipbot-commands-chat-*.bak"))
        assert len(action_backups) == len(command_backups) == 1
        assert action_backups[0].read_bytes() == original_action_bytes
        assert command_backups[0].read_bytes() == original_command_bytes

        # Re-running is idempotent and still backs up both exact input files.
        with contextlib.redirect_stdout(io.StringIO()):
            patcher.main()
        assert json.loads(actions_path.read_bytes().decode("utf-8-sig")) == expected_actions
        assert json.loads(commands_path.read_bytes().decode("utf-8-sig")) == expected_commands
        assert len(closed_checks) == 4
        assert len(list(root.glob("actions.json.pre-tipbot-commands-chat-*.bak"))) == 2
        assert len(list(root.glob("commands.json.pre-tipbot-commands-chat-*.bak"))) == 2

        # A wrong current deterministic ID refuses before either file is written.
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
        assert len(list(root.glob("actions.json.pre-tipbot-commands-chat-*.bak"))) == 2
        assert len(list(root.glob("commands.json.pre-tipbot-commands-chat-*.bak"))) == 2

    print("Disposable pinned-v2.0.7 combined live-patch fixture: PASS; current v2.0.8 import refused")
    print("Old multi-alias command reduced to !tip; exact !тип/!t commands and three type-401 bindings added.")
    print("Explicit-bot central code/references and seven wrappers updated; all unrelated actions/commands/triggers/timers preserved.")
    print("Both byte-exact backups, two closed-host checks, atomic BOM writes, post-write checks and idempotency: OK")
    print("Wrong current deterministic ID refused before writes: OK")


if __name__ == "__main__":
    main()
