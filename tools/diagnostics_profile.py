#!/usr/bin/env python3
"""Shared closed-host, additive/removal profile operations for diagnostics.sb."""
from __future__ import annotations

import codecs
import copy
import csv
import datetime as dt
import hashlib
import json
import os
import shutil
import subprocess
import tempfile
from pathlib import Path

import build_diagnostics_sb as diagnostic

ROOT = Path(__file__).resolve().parent.parent
ACTIONS = Path(r"C:\TipStreamers.bot\app\data\actions.json")
COMMANDS = Path(r"C:\TipStreamers.bot\app\data\commands.json")
HOST_LOCK = Path(r"C:\TipStreamers.bot\app\Streamer.bot.exe.lock")
IMPORT = ROOT / "streamerbot" / "diagnostics.sb"
IMPORT_SHA256 = ROOT / "streamerbot" / "diagnostics.sb.sha256"


def refuse(message: str) -> None:
    raise SystemExit("REFUSED: " + message)


def ensure_host_closed() -> None:
    if HOST_LOCK.exists():
        refuse(f"host lock exists ({HOST_LOCK}); close Streamer.bot and remove only a proven stale lock")
    result = subprocess.run(
        ["tasklist", "/FI", "IMAGENAME eq Streamer.bot.exe", "/FO", "CSV", "/NH"],
        capture_output=True, text=True, encoding="utf-8", errors="replace", check=False,
        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
    )
    if result.returncode != 0:
        refuse("could not determine whether Streamer.bot is running")
    for row in csv.reader(result.stdout.splitlines()):
        if row and row[0].strip().lower() == "streamer.bot.exe":
            refuse("Streamer.bot is running; close it yourself before changing the profile")


def read_json(path: Path) -> dict:
    try:
        value = json.loads(path.read_text(encoding="utf-8-sig"))
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        refuse(f"cannot read valid JSON from {path}: {exc}")
    if not isinstance(value, dict):
        refuse(f"unexpected JSON root in {path}")
    return value


def load_import() -> tuple[dict, dict, dict]:
    try:
        raw = IMPORT.read_bytes()
        checksum_fields = IMPORT_SHA256.read_text(encoding="ascii").strip().split()
        document = diagnostic.decode_sb(raw)
    except (OSError, ValueError, json.JSONDecodeError, EOFError) as exc:
        refuse(f"cannot decode diagnostics.sb: {exc}")
    if (len(checksum_fields) != 2 or checksum_fields[1] != "diagnostics.sb"
            or checksum_fields[0] != hashlib.sha256(raw).hexdigest()):
        refuse("diagnostics.sb checksum mismatch")
    if document != diagnostic.build():
        refuse("diagnostics.sb differs from the deterministic reviewed source")
    diagnostic.validate(document, raw)
    return document, document["data"]["actions"][0], document["data"]["commands"][0]


def matching(items: list[dict], name: str, object_id: str, label: str) -> dict | None:
    found = [item for item in items if item.get("id") == object_id or item.get("name") == name]
    if not found:
        return None
    if len(found) != 1 or found[0].get("id") != object_id or found[0].get("name") != name:
        refuse(f"{label} is ambiguous or has a wrong deterministic ID/name")
    return found[0]


def validate_live(actions: dict, commands: dict) -> None:
    if (actions.get("version") != 24 or not isinstance(actions.get("actions"), list)
            or not isinstance(actions.get("queues"), list)):
        refuse("unexpected actions.json schema; expected version 24 with actions/queues")
    if not isinstance(commands.get("commands"), list):
        refuse("unexpected commands.json schema; expected a commands list")


def collect_ids(value, destination: set[str]) -> None:
    if isinstance(value, dict):
        for key, child in value.items():
            if key == "id" and isinstance(child, str):
                destination.add(child)
            collect_ids(child, destination)
    elif isinstance(value, list):
        for child in value:
            collect_ids(child, destination)


def check_id_collisions(actions: dict, commands: dict, imported_action: dict, imported_command: dict) -> None:
    existing_ids: set[str] = set()
    collect_ids(actions, existing_ids)
    collect_ids(commands, existing_ids)
    wanted_ids: set[str] = set()
    collect_ids(imported_action, wanted_ids)
    collect_ids(imported_command, wanted_ids)
    collisions = existing_ids & wanted_ids
    if collisions:
        refuse("a deterministic diagnostic ID collides with an unrelated current profile object")


def check_alias_conflict(commands: dict, imported_command: dict) -> None:
    alias = imported_command["command"]
    for current in commands["commands"]:
        aliases = str(current.get("command", "")).splitlines()
        if any(line.strip().casefold() == alias.casefold() for line in aliases):
            refuse("another current command already uses !tipbotdiag")


def without_diagnostic(actions: dict, commands: dict) -> tuple[dict, dict]:
    actions_copy = copy.deepcopy(actions)
    commands_copy = copy.deepcopy(commands)
    actions_copy["actions"] = [a for a in actions_copy["actions"] if a.get("id") != diagnostic.fixed_id("action", diagnostic.ACTION_NAME)]
    commands_copy["commands"] = [c for c in commands_copy["commands"] if c.get("id") != diagnostic.fixed_id("command", diagnostic.COMMAND_NAME)]
    return actions_copy, commands_copy


def expected_documents(mode: str, actions: dict, commands: dict,
                       imported_action: dict, imported_command: dict) -> tuple[dict, dict]:
    validate_live(actions, commands)
    expected_actions = copy.deepcopy(actions)
    expected_commands = copy.deepcopy(commands)
    live_action = matching(actions["actions"], diagnostic.ACTION_NAME, imported_action["id"], "diagnostic action")
    live_command = matching(commands["commands"], diagnostic.COMMAND_NAME, imported_command["id"], "diagnostic command")
    if live_action is not None and live_action != imported_action:
        refuse("existing diagnostic action differs from diagnostics.sb; refusing to overwrite/delete it")
    if live_command is not None and live_command != imported_command:
        refuse("existing diagnostic command differs from diagnostics.sb; refusing to overwrite/delete it")

    if mode == "apply":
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
        raise ValueError("Unknown diagnostic profile operation")

    before_actions, before_commands = without_diagnostic(actions, commands)
    after_actions, after_commands = without_diagnostic(expected_actions, expected_commands)
    if before_actions != after_actions or before_commands != after_commands:
        refuse("internal safety diff detected a mutation outside the deterministic diagnostic action/command")
    if actions["queues"] != expected_actions["queues"]:
        refuse("queue mutation detected")
    if mode == "apply":
        if (sum(a.get("id") == imported_action["id"] for a in expected_actions["actions"]) != 1
                or sum(c.get("id") == imported_command["id"] for c in expected_commands["commands"]) != 1):
            refuse("apply must produce exactly one deterministic diagnostic action and command")
    elif (any(a.get("id") == imported_action["id"] for a in expected_actions["actions"])
          or any(c.get("id") == imported_command["id"] for c in expected_commands["commands"])):
        refuse("remove left a deterministic diagnostic object behind")
    return expected_actions, expected_commands


def json_bytes(document: dict) -> bytes:
    return codecs.BOM_UTF8 + json.dumps(document, ensure_ascii=False, separators=(",", ":")).encode("utf-8")


def write_bytes_atomic(path: Path, payload: bytes) -> None:
    temporary = None
    try:
        fd, temporary_name = tempfile.mkstemp(prefix="." + path.stem + "-", suffix=".tmp", dir=str(path.parent))
        temporary = Path(temporary_name)
        with os.fdopen(fd, "wb") as stream:
            stream.write(payload)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, path)
        temporary = None
    finally:
        if temporary is not None:
            temporary.unlink(missing_ok=True)


def backup_and_commit(mode: str, live_actions: dict, live_commands: dict,
                      expected_actions: dict, expected_commands: dict) -> tuple[Path, Path]:
    ensure_host_closed()
    timestamp = dt.datetime.now().strftime("%Y%m%d-%H%M%S-%f")
    suffix = ".pre-tipbot-direct-helix-diag-" + mode + "-" + timestamp + ".bak"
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
            write_bytes_atomic(ACTIONS, json_bytes(expected_actions))
        if expected_commands != live_commands:
            write_bytes_atomic(COMMANDS, json_bytes(expected_commands))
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
    live_actions = read_json(ACTIONS)
    live_commands = read_json(COMMANDS)
    expected_actions, expected_commands = expected_documents(
        mode, live_actions, live_commands, imported_action, imported_command)
    actions_backup, commands_backup = backup_and_commit(
        mode, live_actions, live_commands, expected_actions, expected_commands)
    old_triggers = sum(len(a.get("triggers", [])) for a in live_actions["actions"])
    new_triggers = sum(len(a.get("triggers", [])) for a in expected_actions["actions"])
    print("Host closed checks: 2 passed; diagnostics.sb checksum/deterministic source/IDs verified")
    print(f"Operation: {mode}; actions: {len(live_actions['actions'])} -> {len(expected_actions['actions'])}; "
          f"commands: {len(live_commands['commands'])} -> {len(expected_commands['commands'])}; "
          f"triggers: {old_triggers} -> {new_triggers}")
    print("Every unrelated action/command/subAction/trigger/timer/queue/root setting preserved semantically")
    print(f"Byte-exact backups verified: {actions_backup}; {commands_backup}")
    print("Atomic writes, post-verification and rollback-on-failure armed; no host start/stop performed")
