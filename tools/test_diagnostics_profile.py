#!/usr/bin/env python3
"""Exercise diagnostic apply/remove only against a disposable project-local profile."""
from __future__ import annotations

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
import diagnostics_profile as profile  # noqa: E402


def write_json(path: Path, document: dict) -> None:
    path.write_bytes(profile.json_bytes(document))


def run(mode: str) -> str:
    output = io.StringIO()
    with contextlib.redirect_stdout(output):
        profile.run(mode)
    return output.getvalue()


def refuse(mode: str) -> str:
    try:
        run(mode)
    except SystemExit as exc:
        return str(exc)
    raise AssertionError(f"{mode} fixture was not refused")


def unrelated_action(index: int) -> dict:
    return {
        "id": f"fixture-unrelated-action-{index}",
        "name": "-- DonationAlerts Code" if index == 1 else f"Fixture Unrelated {index}",
        "queue": "fixture-other-queue",
        "enabled": True,
        "triggers": ([{
            "id": f"fixture-unrelated-trigger-{index}", "type": 777,
            "enabled": True, "payload": {"preserve": index},
        }] if index <= 4 else []),
        "subActions": [{
            "id": f"fixture-unrelated-code-{index}", "type": 99999,
            "byteCode": "Zml4dHVyZQ==", "references": ["fixture.dll"],
            "custom": {"preserve": index},
        }],
        "custom": {"preserve": ["all", index]},
    }


def fixture_documents() -> tuple[dict, dict]:
    tipbot = profile.diagnostic.decode_sb((ROOT / "streamerbot" / "tipbot.sb").read_bytes())
    actions = copy.deepcopy(tipbot["data"]["actions"])
    for action in actions:
        if action["name"] in ("TipBot Chat Message", "TipBot Donation", "TipBot Startup"):
            action["triggers"] = [{
                "id": "fixture-host-" + action["name"], "type": 999,
                "enabled": True, "payload": {"preserve": True},
            }]
        if action["name"] in ("TipBot Outbox Retry", "TipBot Online Backup"):
            action["triggers"] = [{
                "id": "fixture-timer-" + action["name"], "type": 888,
                "enabled": True, "interval": {"preserve": True},
            }]
        action["liveMetadata"] = {"preserve": action["name"]}
    actions.extend(unrelated_action(index) for index in range(1, 5))
    assert len(actions) == 15
    assert sum(len(a["triggers"]) for a in actions) == 16
    action_document = {
        "version": 24,
        "actions": actions,
        "queues": copy.deepcopy(tipbot["data"]["queues"]) + [{
            "id": "fixture-other-queue", "blocking": False, "custom": {"preserve": True},
        }],
        "timers": [{"id": "fixture-root-timer", "interval": 30, "custom": {"preserve": True}}],
        "fixtureRootSetting": {"preserve": ["every", "current", "value"]},
    }
    commands = copy.deepcopy(tipbot["data"]["commands"])
    commands.extend([
        {"id": "fixture-da-connect", "name": "!da_connect", "command": "!da_connect",
         "enabled": True, "permittedGroups": ["Broadcaster"], "custom": {"preserve": 1}},
        {"id": "fixture-da-start", "name": "!da_start", "command": "!da_start",
         "enabled": True, "permittedGroups": ["Broadcaster"], "custom": {"preserve": 2}},
    ])
    return action_document, {
        "version": 24, "commands": commands, "fixtureRootSetting": {"preserve": True},
    }


def assert_original_preserved(actions: dict, commands: dict, original_actions: dict, original_commands: dict) -> None:
    before_actions, before_commands = profile.without_diagnostic(original_actions, original_commands)
    after_actions, after_commands = profile.without_diagnostic(actions, commands)
    assert after_actions == before_actions
    assert after_commands == before_commands


def main() -> None:
    original_actions, original_commands = fixture_documents()
    imported_action, imported_command = profile.diagnostic.action(), profile.diagnostic.command()
    with tempfile.TemporaryDirectory(prefix="direct-helix-diag-fixture-", dir=ROOT / "tools") as directory:
        root = Path(directory)
        actions_path = root / "actions.json"
        commands_path = root / "commands.json"
        settings_path = root / "settings.json"
        write_json(actions_path, original_actions)
        write_json(commands_path, original_commands)
        settings_path.write_bytes(b'{"targetCurrency":"RUB","liveSetting":"preserve"}')
        original_action_bytes = actions_path.read_bytes()
        original_command_bytes = commands_path.read_bytes()
        original_settings_bytes = settings_path.read_bytes()
        profile.ACTIONS = actions_path
        profile.COMMANDS = commands_path
        profile.HOST_LOCK = root / "closed-host.lock"

        profile.HOST_LOCK.touch()
        assert "host lock exists" in refuse("apply")
        assert actions_path.read_bytes() == original_action_bytes
        assert commands_path.read_bytes() == original_command_bytes
        assert not list(root.glob("*.bak"))
        profile.HOST_LOCK.unlink()

        closed_checks = []
        profile.ensure_host_closed = lambda: closed_checks.append(True)
        output = run("apply")
        applied_actions = profile.read_json(actions_path)
        applied_commands = profile.read_json(commands_path)
        assert len(applied_actions["actions"]) == 16 and len(applied_commands["commands"]) == 10
        assert sum(len(a["triggers"]) for a in applied_actions["actions"]) == 17
        assert applied_actions["actions"][-1] == imported_action
        assert applied_commands["commands"][-1] == imported_command
        assert_original_preserved(applied_actions, applied_commands, original_actions, original_commands)
        assert len(closed_checks) == 2 and "actions: 15 -> 16" in output
        assert settings_path.read_bytes() == original_settings_bytes
        backups = list(root.glob("*.bak"))
        assert len(backups) == 2
        assert actions_path.read_bytes().startswith(codecs.BOM_UTF8)
        assert commands_path.read_bytes().startswith(codecs.BOM_UTF8)

        applied_action_bytes = actions_path.read_bytes()
        applied_command_bytes = commands_path.read_bytes()
        run("apply")
        assert profile.read_json(actions_path) == applied_actions
        assert profile.read_json(commands_path) == applied_commands
        assert len(closed_checks) == 4 and len(list(root.glob("*.bak"))) == 4

        run("remove")
        assert profile.read_json(actions_path) == original_actions
        assert profile.read_json(commands_path) == original_commands
        assert settings_path.read_bytes() == original_settings_bytes
        assert len(closed_checks) == 6 and len(list(root.glob("*.bak"))) == 6
        removed_action_bytes = actions_path.read_bytes()
        removed_command_bytes = commands_path.read_bytes()
        run("remove")
        assert actions_path.read_bytes() == removed_action_bytes
        assert commands_path.read_bytes() == removed_command_bytes
        assert len(closed_checks) == 8 and len(list(root.glob("*.bak"))) == 8

        # A failed second-file write rolls the first file back byte-exactly.
        write_json(actions_path, original_actions)
        write_json(commands_path, original_commands)
        real_write = profile.write_bytes_atomic
        failed = []
        def fail_commands_once(path: Path, payload: bytes) -> None:
            if path == commands_path and not failed:
                failed.append(True)
                raise OSError("disposable injected second-file failure")
            real_write(path, payload)
        profile.write_bytes_atomic = fail_commands_once
        assert "rolled back byte-exactly" in refuse("apply")
        profile.write_bytes_atomic = real_write
        assert failed and actions_path.read_bytes() == original_action_bytes
        assert commands_path.read_bytes() == original_command_bytes
        assert len(list(root.glob("*.bak"))) == 10

        # Modified diagnostic metadata is never overwritten or deleted implicitly.
        write_json(actions_path, applied_actions)
        write_json(commands_path, applied_commands)
        modified_commands = copy.deepcopy(applied_commands)
        modified_commands["commands"][-1]["userCooldown"] = 99
        write_json(commands_path, modified_commands)
        before_refusal = commands_path.read_bytes()
        assert "existing diagnostic command differs" in refuse("remove")
        assert commands_path.read_bytes() == before_refusal
        assert len(list(root.glob("*.bak"))) == 10

        # Wrong IDs, aliases and deterministic ID collisions fail before backups/writes.
        wrong_id = copy.deepcopy(original_actions)
        wrong_id["actions"][0]["name"] = profile.diagnostic.ACTION_NAME
        write_json(actions_path, wrong_id)
        write_json(commands_path, original_commands)
        before_actions = actions_path.read_bytes()
        assert "wrong deterministic ID/name" in refuse("apply")
        assert actions_path.read_bytes() == before_actions

        alias_conflict = copy.deepcopy(original_commands)
        alias_conflict["commands"][0]["command"] = "!TIPBOTDIAG"
        write_json(actions_path, original_actions)
        write_json(commands_path, alias_conflict)
        before_commands = commands_path.read_bytes()
        assert "already uses !tipbotdiag" in refuse("apply")
        assert commands_path.read_bytes() == before_commands

        id_collision = copy.deepcopy(original_actions)
        id_collision["actions"][-1]["subActions"][0]["id"] = imported_action["subActions"][0]["id"]
        write_json(actions_path, id_collision)
        write_json(commands_path, original_commands)
        before_actions = actions_path.read_bytes()
        assert "ID collides" in refuse("apply")
        assert actions_path.read_bytes() == before_actions
        assert len(list(root.glob("*.bak"))) == 10
        assert settings_path.read_bytes() == original_settings_bytes

        # Every apply backup is the exact pre-operation byte sequence.
        apply_backups = sorted(root.glob("actions.json.pre-tipbot-direct-helix-diag-apply-*.bak"))
        assert apply_backups[0].read_bytes() == original_action_bytes
        assert apply_backups[1].read_bytes() == applied_action_bytes
        remove_backups = sorted(root.glob("commands.json.pre-tipbot-direct-helix-diag-remove-*.bak"))
        assert remove_backups[0].read_bytes() == applied_command_bytes

    print("Disposable direct-Helix profile fixture: PASS")
    print("15 actions/16 triggers/9 commands -> exactly +1/+1/+1; remove restores original semantic documents")
    print("All unrelated subActions/triggers/timers/queues/root settings and separate settings bytes preserved")
    print("Idempotent apply/remove, exact backups, locked/refusal cases and injected-failure byte rollback: OK")


if __name__ == "__main__":
    main()
