#!/usr/bin/env python3
"""Apply the confirmed chat identity and single-alias command fixes offline.

The Streamer.bot host must be closed. The fixed live targets are actions.json and
commands.json under C:\\Streamer.bot\\data. Every other profile file is untouched.
"""
from __future__ import annotations

import codecs
import copy
import csv
import datetime as dt
import json
import os
import shutil
import subprocess
import tempfile
from pathlib import Path

import patch_live_central_reflection as central_patch

ROOT = Path(__file__).resolve().parent.parent
ACTIONS = Path(r"C:\TipStreamers.bot\app\data\actions.json")
COMMANDS = Path(r"C:\TipStreamers.bot\app\data\commands.json")
HOST_LOCK = Path(r"C:\TipStreamers.bot\app\Streamer.bot.exe.lock")
CENTRAL = central_patch.CENTRAL
WRAPPERS = central_patch.WRAPPERS
REQUIRED_HOST_TRIGGERS = {"TipBot Chat Message", "TipBot Donation", "TipBot Startup"}
OLD_TIP_ALIASES = "!tip\n!тип\n!t"
TIP_COMMANDS = (
    ("TipBot !tip", "b7dc294a-a8aa-56a1-9c93-6620ffb09840", "!tip",
     "a4cb2ce4-4643-5bc0-a77c-a13ff13e8bfe"),
    ("TipBot !тип", "67943330-2639-5cbd-a281-01ba8a6c61a2", "!тип",
     "ce3039d7-6dda-578c-a7ad-e7a6617eaacb"),
    ("TipBot !t", "2f39d8ea-465f-51cd-ba60-7332127eaf56", "!t",
     "27c283fb-8f3f-5962-818d-a67a74c4754a"),
)
BALANCE_COMMAND = ("TipBot !скокатипов", "45a20081-5626-5544-bd7a-ecf9e98021c7", "!скокатипов")
TIP_COMMAND_IDS = {command_id for _name, command_id, _alias, _trigger_id in TIP_COMMANDS}
NEW_COMMAND_IDS = {TIP_COMMANDS[1][1], TIP_COMMANDS[2][1]}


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
            refuse("Streamer.bot is running; close it yourself before patching")


def read_json(path: Path) -> dict:
    try:
        value = json.loads(path.read_text(encoding="utf-8-sig"))
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        refuse(f"cannot read valid JSON from {path}: {exc}")
    if not isinstance(value, dict):
        refuse(f"unexpected JSON root in {path}")
    return value


def deterministic_command(commands: list[dict], name: str, command_id: str,
                          label: str, required: bool = True) -> dict | None:
    matches = [c for c in commands if c.get("id") == command_id or c.get("name") == name]
    if not matches and not required:
        return None
    if len(matches) != 1 or matches[0].get("id") != command_id or matches[0].get("name") != name:
        refuse(f"{label} command is missing/ambiguous or has wrong deterministic ID/name: {name} / {command_id}")
    return matches[0]


def validate_command_settings(command: dict, alias: str, label: str) -> None:
    expected = {
        "enabled": True, "include": True, "mode": 0, "location": 1,
        "ignoreBotAccount": True, "ignoreInternal": True, "sources": 1,
    }
    if command.get("command") != alias or any(command.get(field) != value for field, value in expected.items()):
        refuse(f"{label} must be one enabled Twitch-only Basic/Exact alias and ignore bot/internal messages")


def expected_tip_triggers() -> list[dict]:
    return [{
        "commandId": command_id, "id": trigger_id, "type": 401,
        "enabled": True, "exclusions": [],
    } for _name, command_id, _alias, trigger_id in TIP_COMMANDS]


def load_latest_import() -> tuple[dict, dict[str, dict], dict[str, dict]]:
    new_central, new_wrappers = central_patch.load_new_code()
    try:
        document = central_patch.decode_sb(central_patch.IMPORT.read_bytes())
    except (OSError, ValueError, json.JSONDecodeError, EOFError) as exc:
        refuse(f"cannot decode latest tipbot.sb: {exc}")
    imported_commands = document["data"].get("commands", [])
    if len(imported_commands) not in (4, 5):
        refuse("legacy v2.0.7 tipbot.sb must contain the four-command fixture or five single-alias native commands")
    commands: dict[str, dict] = {}
    for name, command_id, alias, _trigger_id in TIP_COMMANDS:
        command = deterministic_command(imported_commands, name, command_id, "new")
        validate_command_settings(command, alias, "new " + name)
        commands[name] = command
    balance_name, balance_id, balance_alias = BALANCE_COMMAND
    balance = deterministic_command(imported_commands, balance_name, balance_id, "new")
    validate_command_settings(balance, balance_alias, "new " + balance_name)
    commands[balance_name] = balance
    if new_wrappers["TipBot Tip Command"].get("triggers") != expected_tip_triggers():
        refuse("latest tipbot.sb does not contain the exact three deterministic type-401 tip bindings")
    return new_central, new_wrappers, commands


def write_json_atomic(path: Path, document: dict) -> None:
    payload = codecs.BOM_UTF8 + json.dumps(
        document, ensure_ascii=False, separators=(",", ":")
    ).encode("utf-8")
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


def main() -> None:
    ensure_host_closed()
    new_central, new_wrappers, imported_commands = load_latest_import()
    live_actions = read_json(ACTIONS)
    live_commands = read_json(COMMANDS)
    if (live_actions.get("version") != 24 or not isinstance(live_actions.get("actions"), list)
            or not isinstance(live_actions.get("queues"), list)):
        refuse("unexpected actions.json schema; expected version 24 with actions/queues")
    if not isinstance(live_commands.get("commands"), list):
        refuse("unexpected commands.json schema; expected a commands list")

    expected_actions = copy.deepcopy(live_actions)
    central_name, central_id, central_subaction_id = CENTRAL
    live_central_action = central_patch.deterministic_action(
        live_actions["actions"], central_name, central_id, "live")
    if central_patch.single_code_block(live_central_action, "live TipBot Code").get("id") != central_subaction_id:
        refuse("live central C# subAction ID differs; refusing to guess which block to patch")
    expected_central = central_patch.single_code_block(central_patch.deterministic_action(
        expected_actions["actions"], central_name, central_id, "expected"), "expected TipBot Code")
    imported_central = central_patch.single_code_block(new_central, "new TipBot Code")
    for field in ("byteCode", "references"):
        expected_central[field] = copy.deepcopy(imported_central[field])

    imported_tip = new_wrappers["TipBot Tip Command"]
    old_tip_trigger = [expected_tip_triggers()[0]]
    for name, (action_id, _method) in WRAPPERS.items():
        live_action = central_patch.deterministic_action(live_actions["actions"], name, action_id, "live")
        if name in REQUIRED_HOST_TRIGGERS and not live_action.get("triggers"):
            refuse(f"required existing host trigger is absent on {name}")
        imported_action = new_wrappers[name]
        if name == "TipBot Tip Command":
            if live_action.get("triggers") not in (old_tip_trigger, imported_action["triggers"]):
                refuse("TipBot Tip Command must have the exact old !tip binding or exact new three bindings")
        elif name == "TipBot Balance Command" and live_action.get("triggers") != imported_action.get("triggers"):
            refuse("deterministic balance command trigger differs")
        live_block = central_patch.single_code_block(live_action, "live " + name)
        imported_block = central_patch.single_code_block(imported_action, "new " + name)
        if live_block.get("id") != imported_block.get("id"):
            refuse(f"C# subAction ID differs on {name}")
        if live_block.get("references") != imported_block.get("references"):
            refuse(f"C# references differ on {name}; wrappers must remain mscorlib-only")
        expected_action = central_patch.deterministic_action(
            expected_actions["actions"], name, action_id, "expected")
        expected_action["triggers"] = copy.deepcopy(
            imported_action["triggers"] if name == "TipBot Tip Command" else live_action["triggers"])
        central_patch.single_code_block(expected_action, "expected " + name)["byteCode"] = imported_block["byteCode"]

    # Prove that only central code/references, seven wrapper code fields, and the
    # tip action's command bindings differ. Chat/Donation/Startup/timers/DA stay intact.
    before_redacted = copy.deepcopy(live_actions)
    expected_redacted = copy.deepcopy(expected_actions)
    wrapper_ids = {action_id for action_id, _method in WRAPPERS.values()}
    tip_action_id = WRAPPERS["TipBot Tip Command"][0]
    for document in (before_redacted, expected_redacted):
        for action in document["actions"]:
            if action.get("id") == central_id:
                block = central_patch.single_code_block(action, "diff TipBot Code")
                block["byteCode"] = block["references"] = "REDACTED"
            elif action.get("id") in wrapper_ids:
                central_patch.single_code_block(action, "diff " + action["name"])["byteCode"] = "REDACTED"
            if action.get("id") == tip_action_id:
                action["triggers"] = "REDACTED"
    if before_redacted != expected_redacted:
        refuse("internal safety diff detected an actions.json mutation outside the approved fields")
    if live_actions["queues"] != expected_actions["queues"]:
        refuse("queue mutation detected")

    live_command_list = live_commands["commands"]
    tip_name, tip_id, tip_alias, _tip_trigger_id = TIP_COMMANDS[0]
    live_tip = deterministic_command(live_command_list, tip_name, tip_id, "live")
    if live_tip.get("command") not in (OLD_TIP_ALIASES, tip_alias):
        refuse("existing TipBot !tip does not have the confirmed old multi-alias value or current !tip value")
    # Validate identity/matching fields without overwriting cooldowns, permissions, or other live fields.
    validate_command_settings(live_tip, live_tip["command"], "live " + tip_name)
    balance_name, balance_id, balance_alias = BALANCE_COMMAND
    live_balance = deterministic_command(live_command_list, balance_name, balance_id, "live")
    validate_command_settings(live_balance, balance_alias, "live " + balance_name)
    for name, command_id, alias, _trigger_id in TIP_COMMANDS[1:]:
        existing = deterministic_command(live_command_list, name, command_id, "live", required=False)
        if existing is not None and existing != imported_commands[name]:
            refuse(f"existing split command differs from the deterministic import: {name}")

    expected_commands = copy.deepcopy(live_commands)
    replacement = copy.deepcopy(live_tip)
    replacement["command"] = tip_alias
    rebuilt_commands = []
    for command in live_command_list:
        command_id = command.get("id")
        if command_id in NEW_COMMAND_IDS:
            continue
        rebuilt_commands.append(copy.deepcopy(command))
        if command_id == tip_id:
            rebuilt_commands[-1] = replacement
            rebuilt_commands.extend(copy.deepcopy(imported_commands[name]) for name, *_rest in TIP_COMMANDS[1:])
    expected_commands["commands"] = rebuilt_commands

    # Every non-tip command, including balance and all DonationAlerts commands,
    # must remain semantically byte-for-byte equal in the JSON documents.
    before_other_commands = [c for c in live_command_list if c.get("id") not in TIP_COMMAND_IDS]
    after_other_commands = [c for c in rebuilt_commands if c.get("id") not in TIP_COMMAND_IDS]
    if before_other_commands != after_other_commands:
        refuse("balance, DonationAlerts, or another unrelated command would change")
    before_root = {key: value for key, value in live_commands.items() if key != "commands"}
    after_root = {key: value for key, value in expected_commands.items() if key != "commands"}
    if before_root != after_root:
        refuse("commands.json root settings would change")
    if len(rebuilt_commands) != len(live_command_list) + 2 - len(
            [c for c in live_command_list if c.get("id") in NEW_COMMAND_IDS]):
        refuse("internal command-count check failed")

    ensure_host_closed()
    timestamp = dt.datetime.now().strftime("%Y%m%d-%H%M%S-%f")
    suffix = ".pre-tipbot-commands-chat-" + timestamp + ".bak"
    actions_backup = ACTIONS.with_name(ACTIONS.name + suffix)
    commands_backup = COMMANDS.with_name(COMMANDS.name + suffix)
    original_actions = ACTIONS.read_bytes()
    original_commands = COMMANDS.read_bytes()
    shutil.copy2(ACTIONS, actions_backup)
    shutil.copy2(COMMANDS, commands_backup)
    write_json_atomic(ACTIONS, expected_actions)
    write_json_atomic(COMMANDS, expected_commands)

    raw_actions = ACTIONS.read_bytes()
    raw_commands = COMMANDS.read_bytes()
    verified_actions = read_json(ACTIONS)
    verified_commands = read_json(COMMANDS)
    if (not raw_actions.startswith(codecs.BOM_UTF8) or not raw_commands.startswith(codecs.BOM_UTF8)
            or verified_actions != expected_actions or verified_commands != expected_commands):
        refuse(f"post-write document verification failed; originals are at {actions_backup} and {commands_backup}")
    if actions_backup.read_bytes() != original_actions or commands_backup.read_bytes() != original_commands:
        refuse("backup verification failed")
    verified_tip_action = central_patch.deterministic_action(
        verified_actions["actions"], "TipBot Tip Command", tip_action_id, "verified")
    if verified_tip_action.get("triggers") != expected_tip_triggers():
        refuse("post-write three-command trigger verification failed")
    for name, command_id, alias, _trigger_id in TIP_COMMANDS:
        command = deterministic_command(verified_commands["commands"], name, command_id, "verified")
        validate_command_settings(command, alias, "verified " + name)

    old_trigger_count = sum(len(a.get("triggers", [])) for a in live_actions["actions"])
    new_trigger_count = sum(len(a.get("triggers", [])) for a in verified_actions["actions"])
    print("Host closed checks: 2 passed; latest import checksum/schema and deterministic IDs: OK")
    print("Central explicit-bot chat code/references and all seven wrappers updated from latest tipbot.sb: OK")
    print("Tip aliases: three separate Basic/Exact Twitch-only commands; tip action type-401 triggers: 3")
    print(f"Actions preserved: {len(verified_actions['actions'])}; commands: {len(live_command_list)} -> {len(rebuilt_commands)}")
    print(f"Queues preserved: {len(verified_actions['queues'])}; triggers: {old_trigger_count} -> {new_trigger_count} (only +2 tip bindings)")
    print("Chat/Donation/Startup/timer triggers, balance and DonationAlerts code/commands, and other settings preserved.")
    print(f"Atomic UTF-8 BOM writes verified. Backups: {actions_backup}; {commands_backup}")


if __name__ == "__main__":
    main()
