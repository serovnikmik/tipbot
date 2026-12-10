#!/usr/bin/env python3
"""Closed-host DA central update plus additive/removable rendering diagnostic."""
from __future__ import annotations

import codecs
import copy
import datetime as dt
import hashlib
import json
import shutil
from pathlib import Path

import build_diagnostics_da_sb as diagnostic
import diagnostics_profile as common
import patch_live_da_oauth as central

ROOT = Path(__file__).resolve().parent.parent
ACTIONS = Path(r"C:\TipStreamers.bot\app\data\actions.json")
COMMANDS = Path(r"C:\TipStreamers.bot\app\data\commands.json")
HOST_LOCK = Path(r"C:\TipStreamers.bot\app\Streamer.bot.exe.lock")
IMPORT = ROOT / "streamerbot" / "diagnostics_da.sb"
IMPORT_SHA256 = ROOT / "streamerbot" / "diagnostics_da.sb.sha256"


def refuse(message: str) -> None:
    raise SystemExit("REFUSED: " + message)


def ensure_host_closed() -> None:
    # Keep one guard implementation, but allow fixtures to redirect this module's paths.
    original = common.HOST_LOCK
    common.HOST_LOCK = HOST_LOCK
    try:
        common.ensure_host_closed()
    finally:
        common.HOST_LOCK = original


def read_json(path: Path) -> dict:
    return common.read_json(path)


def load_import() -> tuple[dict, dict, dict]:
    try:
        raw = IMPORT.read_bytes()
        checksum_fields = IMPORT_SHA256.read_text(encoding="ascii").strip().split()
        document = diagnostic.decode_sb(raw)
    except (OSError, ValueError, json.JSONDecodeError, EOFError) as exc:
        refuse(f"cannot decode diagnostics_da.sb: {exc}")
    if (len(checksum_fields) != 2 or checksum_fields[1] != "diagnostics_da.sb"
            or checksum_fields[0] != hashlib.sha256(raw).hexdigest()):
        refuse("diagnostics_da.sb checksum mismatch")
    if document != diagnostic.build():
        refuse("diagnostics_da.sb differs from the deterministic reviewed source")
    diagnostic.validate(document, raw)
    return document, document["data"]["actions"][0], document["data"]["commands"][0]


def without_diagnostic(actions: dict, commands: dict) -> tuple[dict, dict]:
    actions_copy = copy.deepcopy(actions)
    commands_copy = copy.deepcopy(commands)
    actions_copy["actions"] = [
        a for a in actions_copy["actions"] if a.get("id") != diagnostic.fixed_id("action", diagnostic.ACTION_NAME)
    ]
    commands_copy["commands"] = [
        c for c in commands_copy["commands"] if c.get("id") != diagnostic.fixed_id("command", diagnostic.COMMAND_NAME)
    ]
    return actions_copy, commands_copy


def check_id_collisions(actions: dict, commands: dict,
                        imported_action: dict, imported_command: dict) -> None:
    existing_ids: set[str] = set()
    common.collect_ids(actions, existing_ids)
    common.collect_ids(commands, existing_ids)
    wanted_ids: set[str] = set()
    common.collect_ids(imported_action, wanted_ids)
    common.collect_ids(imported_command, wanted_ids)
    if existing_ids & wanted_ids:
        refuse("a deterministic DA diagnostic ID collides with an unrelated current profile object")


def check_alias_conflict(commands: dict, imported_command: dict) -> None:
    alias = imported_command["command"]
    for current in commands["commands"]:
        aliases = str(current.get("command", "")).splitlines()
        if any(line.strip().casefold() == alias.casefold() for line in aliases):
            refuse("another current command already uses !tipbotdadiag")


def expected_documents(mode: str, actions: dict, commands: dict,
                       imported_action: dict, imported_command: dict,
                       new_central_action: dict | None) -> tuple[dict, dict, bool]:
    common.validate_live(actions, commands)
    expected_actions = copy.deepcopy(actions)
    expected_commands = copy.deepcopy(commands)
    live_action = common.matching(actions["actions"], diagnostic.ACTION_NAME,
                                  imported_action["id"], "DA diagnostic action")
    live_command = common.matching(commands["commands"], diagnostic.COMMAND_NAME,
                                   imported_command["id"], "DA diagnostic command")
    if live_action is not None and live_action != imported_action:
        refuse("existing DA diagnostic action differs from diagnostics_da.sb; refusing to overwrite/delete it")
    if live_command is not None and live_command != imported_command:
        refuse("existing DA diagnostic command differs from diagnostics_da.sb; refusing to overwrite/delete it")

    central_changed = False
    if mode == "apply":
        if new_central_action is None:
            raise ValueError("Apply requires the reviewed DonationAlerts central action")
        imported_block = central.single_code_block(new_central_action, "new DonationAlerts code")
        live_central = central.matching_action(actions["actions"], new_central_action, "live")
        live_block = central.single_code_block(live_central, "live DonationAlerts code")
        if live_block.get("id") != imported_block.get("id"):
            refuse("live DonationAlerts C# subAction ID differs; refusing to guess which block to patch")
        expected_central = central.matching_action(expected_actions["actions"], new_central_action, "expected")
        expected_block = central.single_code_block(expected_central, "expected DonationAlerts code")
        central_changed = expected_block.get("byteCode") != imported_block["byteCode"]
        expected_block["byteCode"] = imported_block["byteCode"]
        for field in ("precompile", "references", "id", "name"):
            if expected_block.get(field) != live_block.get(field):
                refuse(f"DonationAlerts {field} would change")

        base_actions, base_commands = without_diagnostic(actions, commands)
        check_id_collisions(base_actions, base_commands, imported_action, imported_command)
        if live_command is None:
            check_alias_conflict(commands, imported_command)
        if live_action is None:
            expected_actions["actions"].append(copy.deepcopy(imported_action))
        if live_command is None:
            expected_commands["commands"].append(copy.deepcopy(imported_command))
    elif mode == "remove":
        expected_actions["actions"] = [a for a in expected_actions["actions"] if a.get("id") != imported_action["id"]]
        expected_commands["commands"] = [c for c in expected_commands["commands"] if c.get("id") != imported_command["id"]]
    else:
        raise ValueError("Unknown DA diagnostic profile operation")

    # Remove the exact diagnostic from both sides, and redact only DA central code on apply.
    # Everything else, including direct Helix diagnostics/native responses, must compare equal.
    before_actions, before_commands = without_diagnostic(actions, commands)
    after_actions, after_commands = without_diagnostic(expected_actions, expected_commands)
    if mode == "apply":
        for document in (before_actions, after_actions):
            action = central.matching_action(document["actions"], new_central_action, "safety diff")
            central.single_code_block(action, "safety diff")["byteCode"] = "REDACTED"
    if before_actions != after_actions or before_commands != after_commands:
        refuse("internal safety diff detected a mutation outside DA central byteCode/diagnostic objects")
    if actions["queues"] != expected_actions["queues"]:
        refuse("queue mutation detected")
    if mode == "apply":
        if (sum(a.get("id") == imported_action["id"] for a in expected_actions["actions"]) != 1
                or sum(c.get("id") == imported_command["id"] for c in expected_commands["commands"]) != 1):
            refuse("apply must produce exactly one deterministic DA diagnostic action and command")
    elif (any(a.get("id") == imported_action["id"] for a in expected_actions["actions"])
          or any(c.get("id") == imported_command["id"] for c in expected_commands["commands"])):
        refuse("remove left a deterministic DA diagnostic object behind")
    return expected_actions, expected_commands, central_changed


def write_bytes_atomic(path: Path, payload: bytes) -> None:
    common.write_bytes_atomic(path, payload)


def backup_and_commit(mode: str, live_actions: dict, live_commands: dict,
                      expected_actions: dict, expected_commands: dict) -> tuple[Path, Path]:
    ensure_host_closed()
    timestamp = dt.datetime.now().strftime("%Y%m%d-%H%M%S-%f")
    suffix = ".pre-tipbot-da-render-diag-" + mode + "-" + timestamp + ".bak"
    actions_backup = ACTIONS.with_name(ACTIONS.name + suffix)
    commands_backup = COMMANDS.with_name(COMMANDS.name + suffix)
    original_actions = ACTIONS.read_bytes()
    original_commands = COMMANDS.read_bytes()
    shutil.copy2(ACTIONS, actions_backup)
    shutil.copy2(COMMANDS, commands_backup)
    if actions_backup.read_bytes() != original_actions or commands_backup.read_bytes() != original_commands:
        refuse("byte-exact backup verification failed before any profile write")

    try:
        if expected_actions != live_actions:
            write_bytes_atomic(ACTIONS, common.json_bytes(expected_actions))
        if expected_commands != live_commands:
            write_bytes_atomic(COMMANDS, common.json_bytes(expected_commands))
        verified_actions = read_json(ACTIONS)
        verified_commands = read_json(COMMANDS)
        if verified_actions != expected_actions or verified_commands != expected_commands:
            raise ValueError("post-write semantic verification failed")
        if expected_actions != live_actions and not ACTIONS.read_bytes().startswith(codecs.BOM_UTF8):
            raise ValueError("actions.json UTF-8 BOM verification failed")
        if expected_commands != live_commands and not COMMANDS.read_bytes().startswith(codecs.BOM_UTF8):
            raise ValueError("commands.json UTF-8 BOM verification failed")
    except (Exception, SystemExit) as exc:
        rollback_error = None
        try:
            if ACTIONS.read_bytes() != original_actions:
                write_bytes_atomic(ACTIONS, original_actions)
            if COMMANDS.read_bytes() != original_commands:
                write_bytes_atomic(COMMANDS, original_commands)
            if ACTIONS.read_bytes() != original_actions or COMMANDS.read_bytes() != original_commands:
                raise ValueError("rollback byte comparison failed")
        except Exception as rollback_exc:
            rollback_error = rollback_exc
        if rollback_error is not None:
            refuse(f"profile operation failed ({exc}); rollback also failed ({rollback_error}); use backups {actions_backup} and {commands_backup}")
        refuse(f"profile operation failed and was rolled back byte-exactly ({exc}); backups: {actions_backup}; {commands_backup}")
    return actions_backup, commands_backup


def run(mode: str) -> None:
    ensure_host_closed()
    _document, imported_action, imported_command = load_import()
    new_central_action = central.load_new_action() if mode == "apply" else None
    live_actions = read_json(ACTIONS)
    live_commands = read_json(COMMANDS)
    expected_actions, expected_commands, central_changed = expected_documents(
        mode, live_actions, live_commands, imported_action, imported_command, new_central_action)
    actions_backup, commands_backup = backup_and_commit(
        mode, live_actions, live_commands, expected_actions, expected_commands)
    old_triggers = sum(len(a.get("triggers", [])) for a in live_actions["actions"])
    new_triggers = sum(len(a.get("triggers", [])) for a in expected_actions["actions"])
    print("Host closed checks: 2 passed; deterministic imports/checksums/source/IDs verified")
    print(f"Operation: {mode}; actions: {len(live_actions['actions'])} -> {len(expected_actions['actions'])}; "
          f"commands: {len(live_commands['commands'])} -> {len(expected_commands['commands'])}; "
          f"triggers: {old_triggers} -> {new_triggers}")
    if mode == "apply":
        print("DonationAlerts central byteCode changed: " + ("yes" if central_changed else "no (already current)"))
    else:
        print("DonationAlerts central production code retained; only the exact DA diagnostic was removed")
    print("Every unrelated action/command/subAction/trigger/timer/queue/native response/root setting preserved")
    print(f"Byte-exact backups verified: {actions_backup}; {commands_backup}")
    print("Atomic writes, post-verification and rollback-on-failure armed; no host start/stop performed")
