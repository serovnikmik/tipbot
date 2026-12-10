#!/usr/bin/env python3
"""Exercise DA central+diagnostic apply/remove only on disposable local fixtures."""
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
import build_diagnostics_sb as direct  # noqa: E402
import da_diagnostics_profile as profile  # noqa: E402


def write_json(path: Path, document: dict) -> None:
    path.write_bytes(profile.common.json_bytes(document))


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


def fixture_documents(include_direct: bool = True) -> tuple[dict, dict]:
    patched = profile.central.decode_sb(profile.central.IMPORT.read_bytes())
    tipbot = profile.central.decode_sb((ROOT / "streamerbot" / "tipbot.sb").read_bytes())
    actions = copy.deepcopy(patched["data"]["actions"] + tipbot["data"]["actions"])
    commands = copy.deepcopy(patched["data"]["commands"] + tipbot["data"]["commands"])
    if include_direct:
        actions.append(direct.action())
        commands.append(direct.command())

    source_action = profile.central.imported_action(patched)
    target = profile.central.matching_action(actions, source_action, "fixture")
    block = profile.central.single_code_block(target, "fixture")
    block["byteCode"] = "b2xkIGxpdmUgREEgc291cmNl"
    block["precompile"] = False
    block["references"] = ["fixture-existing-da-reference.dll"]
    for action in actions:
        action["liveMetadata"] = {"preserve": action["name"]}
        if action["name"] in ("TipBot Chat Message", "TipBot Donation", "TipBot Startup"):
            action["triggers"].append({
                "id": "fixture-host-" + action["name"], "type": 999,
                "enabled": True, "payload": {"preserve": True},
            })
        if action["name"] in ("TipBot Outbox Retry", "TipBot Online Backup"):
            action["triggers"].append({
                "id": "fixture-timer-" + action["name"], "type": 888,
                "enabled": True, "interval": {"preserve": True},
            })
        if action["name"] == "-- DonationAlerts Enable Background Watcher":
            action["subActions"].append({
                "id": "fixture-unrelated-da-native-response", "type": 10,
                "text": "existing DA response", "custom": {"preserve": True},
            })
    return {
        "version": 24, "actions": actions,
        "queues": copy.deepcopy(tipbot["data"]["queues"] + patched["data"]["queues"]),
        "timers": [{"id": "fixture-root-timer", "interval": 30, "custom": {"preserve": True}}],
        "fixtureRootSetting": {"preserve": ["every", "current", "value"]},
    }, {
        "version": 24, "commands": commands, "fixtureRootSetting": {"preserve": True},
    }


def redacted_without_diag(actions: dict, commands: dict) -> tuple[dict, dict]:
    actions, commands = profile.without_diagnostic(actions, commands)
    source = profile.central.load_new_action()
    action = profile.central.matching_action(actions["actions"], source, "fixture redaction")
    profile.central.single_code_block(action, "fixture redaction")["byteCode"] = "REDACTED"
    return actions, commands


def main() -> None:
    original_actions, original_commands = fixture_documents(include_direct=True)
    imported_action, imported_command = profile.diagnostic.action(), profile.diagnostic.command()
    source_central = profile.central.load_new_action()
    source_block = profile.central.single_code_block(source_central, "source")
    with tempfile.TemporaryDirectory(prefix="da-render-diag-fixture-", dir=ROOT / "tools") as directory:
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
        old_count = len(original_actions["actions"])
        assert len(applied_actions["actions"]) == old_count + 1
        assert len(applied_commands["commands"]) == len(original_commands["commands"]) + 1
        assert applied_actions["actions"][-1] == imported_action
        assert applied_commands["commands"][-1] == imported_command
        target = profile.central.matching_action(applied_actions["actions"], source_central, "applied")
        target_block = profile.central.single_code_block(target, "applied")
        assert target_block["byteCode"] == source_block["byteCode"]
        assert target_block["precompile"] is False
        assert target_block["references"] == ["fixture-existing-da-reference.dll"]
        assert redacted_without_diag(applied_actions, applied_commands) == redacted_without_diag(
            original_actions, original_commands)
        direct_action = direct.action()
        assert next(a for a in applied_actions["actions"] if a["id"] == direct_action["id"])["liveMetadata"]
        assert len(closed_checks) == 2 and "central byteCode changed: yes" in output
        assert settings_path.read_bytes() == original_settings_bytes
        assert len(list(root.glob("*.bak"))) == 2
        assert actions_path.read_bytes().startswith(codecs.BOM_UTF8)
        assert commands_path.read_bytes().startswith(codecs.BOM_UTF8)

        run("apply")  # Idempotent central + action/command rerun.
        assert profile.read_json(actions_path) == applied_actions
        assert profile.read_json(commands_path) == applied_commands
        assert len(closed_checks) == 4 and len(list(root.glob("*.bak"))) == 4

        run("remove")
        removed_actions = profile.read_json(actions_path)
        removed_commands = profile.read_json(commands_path)
        expected_removed_actions, expected_removed_commands, _ = profile.expected_documents(
            "remove", applied_actions, applied_commands, imported_action, imported_command, None)
        assert removed_actions == expected_removed_actions and removed_commands == expected_removed_commands
        target = profile.central.matching_action(removed_actions["actions"], source_central, "removed")
        assert profile.central.single_code_block(target, "removed")["byteCode"] == source_block["byteCode"]
        assert any(a.get("id") == direct_action["id"] for a in removed_actions["actions"])
        assert settings_path.read_bytes() == original_settings_bytes
        assert len(closed_checks) == 6 and len(list(root.glob("*.bak"))) == 6

        # A failed commands write rolls the central/action update back byte-exactly.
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
        assert len(list(root.glob("*.bak"))) == 8

        # Wrong central IDs, modified diagnostics, aliases and collisions fail before backups/writes.
        wrong_central = copy.deepcopy(original_actions)
        source = profile.central.load_new_action()
        wrong_central_action = profile.central.matching_action(wrong_central["actions"], source, "wrong")
        wrong_central_action["id"] = "fixture-wrong-central-id"
        write_json(actions_path, wrong_central)
        write_json(commands_path, original_commands)
        before_actions = actions_path.read_bytes()
        assert "missing/ambiguous or has a different ID" in refuse("apply")
        assert actions_path.read_bytes() == before_actions
        assert len(list(root.glob("*.bak"))) == 8

        write_json(actions_path, applied_actions)
        modified_commands = copy.deepcopy(applied_commands)
        modified_commands["commands"][-1]["userCooldown"] = 99
        write_json(commands_path, modified_commands)
        before_commands = commands_path.read_bytes()
        assert "existing DA diagnostic command differs" in refuse("remove")
        assert commands_path.read_bytes() == before_commands
        assert len(list(root.glob("*.bak"))) == 8

        alias_conflict = copy.deepcopy(original_commands)
        alias_conflict["commands"][0]["command"] = "!TIPBOTDADIAG"
        write_json(actions_path, original_actions)
        write_json(commands_path, alias_conflict)
        assert "already uses !tipbotdadiag" in refuse("apply")
        assert len(list(root.glob("*.bak"))) == 8

        id_collision = copy.deepcopy(original_actions)
        id_collision["actions"][-1]["subActions"][0]["id"] = imported_action["subActions"][0]["id"]
        write_json(actions_path, id_collision)
        write_json(commands_path, original_commands)
        before_actions = actions_path.read_bytes()
        assert "ID collides" in refuse("apply")
        assert actions_path.read_bytes() == before_actions
        assert len(list(root.glob("*.bak"))) == 8
        assert settings_path.read_bytes() == original_settings_bytes

        # Also prove apply/remove when the unrelated direct Helix diagnostic is absent.
        no_direct_actions, no_direct_commands = fixture_documents(include_direct=False)
        write_json(actions_path, no_direct_actions)
        write_json(commands_path, no_direct_commands)
        run("apply")
        run("remove")
        final_actions = profile.read_json(actions_path)
        final_commands = profile.read_json(commands_path)
        assert not any(a.get("id") == direct.action()["id"] for a in final_actions["actions"])
        assert not any(a.get("id") == imported_action["id"] for a in final_actions["actions"])
        assert not any(c.get("id") == imported_command["id"] for c in final_commands["commands"])
        target = profile.central.matching_action(final_actions["actions"], source_central, "no direct")
        assert profile.central.single_code_block(target, "no direct")["byteCode"] == source_block["byteCode"]
        assert settings_path.read_bytes() == original_settings_bytes

        apply_backups = sorted(root.glob("actions.json.pre-tipbot-da-render-diag-apply-*.bak"))
        assert apply_backups[0].read_bytes() == original_action_bytes
        assert apply_backups[2].read_bytes() == original_action_bytes  # rollback-case pre-write backup

    print("Disposable DA central+rendering diagnostic profile fixture: PASS")
    print("Apply updates only DA central byteCode and adds exactly one action/command/trigger")
    print("Remove retains production central code and removes only the exact DA diagnostic")
    print("Direct Helix diagnostic present/absent, native responses, timers, queues and root settings preserved")
    print("Idempotency, exact backups, refusal cases and injected-failure byte rollback: OK")


if __name__ == "__main__":
    main()
