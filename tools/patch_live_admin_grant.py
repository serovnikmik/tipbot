#!/usr/bin/env python3
"""Closed-host patch for the native !датьтипы admin grant action/command.

Only the deterministic TipBot code, the admin action/command, and their native
binding are changed. Existing triggers, timers, queues, and DonationAlerts data
are preserved. The fixed live profile is never used by the disposable tests.
"""
from __future__ import annotations

import codecs
import copy
import datetime as dt
import hashlib
import json
import shutil
from pathlib import Path

import patch_live_central_reflection as central_patch
from adapter_isolation import validate_minimal_wrapper
from patch_live_commands_and_chat import write_json_atomic

ROOT = Path(__file__).resolve().parent.parent
ACTIONS = Path(r"C:\TipStreamers.bot\app\data\actions.json")
COMMANDS = Path(r"C:\TipStreamers.bot\app\data\commands.json")
HOST_LOCK = Path(r"C:\TipStreamers.bot\app\Streamer.bot.exe.lock")
ADMIN_ACTION_NAME = "TipBot Admin Grant"
ADMIN_ACTION_ID = "a25d6603-0b4d-515c-96b5-e5280b3453c5"
ADMIN_SUBACTION_ID = "42136e14-afe3-5646-9bfc-adeb86de6de7"
ADMIN_COMMAND_NAME = "TipBot !датьтипы"
ADMIN_COMMAND_ID = "47375fb2-b039-539d-874c-23e290e78eac"
ADMIN_ALIAS = "!датьтипы"
ADMIN_TRIGGER_ID = "e5fa74f1-de76-5022-a2ad-e90a5e9c0b82"
QUEUE_ID = "afbddd93-30b4-541f-8d6d-1582878bd657"
ADMIN_GROUPS = ["Broadcaster", "Moderator"]
BACKUP_SUFFIX = ".pre-tipbot-admin-grant-"


def refuse(message: str) -> None:
    raise SystemExit("REFUSED: " + message)


def ensure_host_closed() -> None:
    central_patch.HOST_LOCK = HOST_LOCK
    central_patch.ensure_host_closed()


def deterministic_command(commands: list[dict], name: str, command_id: str,
                          required: bool = True) -> dict | None:
    matches = [c for c in commands if c.get("id") == command_id or c.get("name") == name]
    if not matches and not required:
        return None
    if len(matches) != 1 or matches[0].get("id") != command_id or matches[0].get("name") != name:
        refuse(f"command is missing/ambiguous or has wrong deterministic ID/name: {name} / {command_id}")
    return matches[0]


def validate_admin_command(command: dict) -> None:
    expected = {
        "enabled": True, "include": True, "mode": 0, "command": ADMIN_ALIAS,
        "location": 0, "ignoreBotAccount": True, "ignoreInternal": True,
        "sources": 1, "caseSensitive": False, "grantType": 0,
        "permittedUsers": [], "permittedGroups": ADMIN_GROUPS,
    }
    if any(command.get(key) != value for key, value in expected.items()):
        refuse("admin command must be enabled Twitch-only Basic/Start with Allow Broadcaster+Moderator and no users")


def expected_admin_trigger() -> list[dict]:
    return [{
        "commandId": ADMIN_COMMAND_ID, "id": ADMIN_TRIGGER_ID, "type": 401,
        "enabled": True, "exclusions": [],
    }]


def load_latest_import() -> tuple[dict, dict[str, dict], dict, dict, dict]:
    new_central, new_wrappers = central_patch.load_new_code()
    try:
        raw = central_patch.IMPORT.read_bytes()
        checksum_fields = central_patch.IMPORT_SHA256.read_text(encoding="ascii").strip().split()
        document = central_patch.decode_sb(raw)
    except (OSError, ValueError, json.JSONDecodeError, EOFError) as exc:
        refuse(f"cannot decode latest tipbot.sb: {exc}")
    if len(checksum_fields) != 2 or checksum_fields[0] != hashlib.sha256(raw).hexdigest():
        refuse("latest tipbot.sb checksum mismatch")
    if len(document["data"].get("actions", [])) != 9 or len(document["data"].get("commands", [])) != 5:
        refuse("legacy v2.0.7 tipbot.sb must contain nine deterministic actions and five commands")
    admin_action = central_patch.deterministic_action(
        document["data"]["actions"], ADMIN_ACTION_NAME, ADMIN_ACTION_ID, "new admin")
    admin_block = central_patch.single_code_block(admin_action, "new admin")
    if (admin_action.get("queue") != QUEUE_ID or admin_action.get("concurrent") is not False
            or admin_action.get("enabled") is not True
            or admin_action.get("triggers") != expected_admin_trigger()
            or admin_block.get("id") != ADMIN_SUBACTION_ID
            or admin_block.get("references") != [central_patch.MSCORLIB]):
        refuse("new admin action queue/trigger/subAction contract differs")
    try:
        validate_minimal_wrapper(central_patch.embedded_source(admin_block, "new admin"), "AdminGrantCommand")
    except ValueError as exc:
        refuse("new admin wrapper validation failed: " + str(exc))
    admin_command = deterministic_command(document["data"]["commands"], ADMIN_COMMAND_NAME, ADMIN_COMMAND_ID)
    validate_admin_command(admin_command)
    return new_central, new_wrappers, admin_action, admin_command, document


def validate_original_profile(actions: dict, imported_wrappers: dict[str, dict], document: dict) -> None:
    if (actions.get("version") != 24 or not isinstance(actions.get("actions"), list)
            or not isinstance(actions.get("queues"), list)):
        refuse("unexpected actions.json schema; expected version 24 with actions/queues")
    queues = [q for q in actions["queues"] if q.get("id") == QUEUE_ID]
    if len(queues) != 1 or queues[0].get("name") != "TipBot State" or queues[0].get("blocking") is not True:
        refuse("deterministic blocking TipBot State queue is missing/ambiguous")
    central = central_patch.deterministic_action(
        actions["actions"], central_patch.CENTRAL[0], central_patch.CENTRAL[1], "live")
    if central_patch.single_code_block(central, "live central").get("id") != central_patch.CENTRAL[2]:
        refuse("live central subAction ID differs")
    imported_by_name = {a["name"]: a for a in document["data"]["actions"]}
    for name, (action_id, _method) in central_patch.WRAPPERS.items():
        live = central_patch.deterministic_action(actions["actions"], name, action_id, "live")
        if name in central_patch.REQUIRED_HOST_TRIGGERS and not live.get("triggers"):
            refuse(f"required existing host trigger is absent on {name}")
        imported = imported_wrappers[name]
        if name in central_patch.COMMAND_TRIGGERS and live.get("triggers") != imported.get("triggers"):
            refuse(f"deterministic command trigger differs on {name}")
        live_block = central_patch.single_code_block(live, "live " + name)
        imported_block = central_patch.single_code_block(imported, "new " + name)
        if (live_block.get("id") != imported_block.get("id")
                or live_block.get("references") != imported_block.get("references")):
            refuse(f"live wrapper subAction ID/references differ on {name}")
        if imported_by_name[name]["queue"] != QUEUE_ID or live.get("queue") != QUEUE_ID:
            refuse(f"TipBot action is not on deterministic TipBot State: {name}")


def main() -> None:
    ensure_host_closed()
    new_central, new_wrappers, imported_admin, imported_command, document = load_latest_import()
    live_actions = central_patch.read_json(ACTIONS)
    live_commands = central_patch.read_json(COMMANDS)
    if not isinstance(live_commands.get("commands"), list):
        refuse("unexpected commands.json schema; expected a commands list")
    validate_original_profile(live_actions, new_wrappers, document)

    imported_commands = document["data"]["commands"]
    for imported in imported_commands:
        if imported["id"] == ADMIN_COMMAND_ID:
            continue
        current = deterministic_command(live_commands["commands"], imported["name"], imported["id"])
        for field in ("command", "enabled", "mode", "location", "ignoreBotAccount", "ignoreInternal", "sources"):
            if current.get(field) != imported.get(field):
                refuse(f"current deterministic command field differs on {imported['name']}: {field}")

    expected_actions = copy.deepcopy(live_actions)
    expected_commands = copy.deepcopy(live_commands)
    central_id = central_patch.CENTRAL[1]
    expected_central_action = central_patch.deterministic_action(
        expected_actions["actions"], central_patch.CENTRAL[0], central_id, "expected")
    expected_central = central_patch.single_code_block(expected_central_action, "expected central")
    imported_central = central_patch.single_code_block(new_central, "new central")
    for field in ("byteCode", "references"):
        expected_central[field] = copy.deepcopy(imported_central[field])
    for name, (action_id, _method) in central_patch.WRAPPERS.items():
        expected_action = central_patch.deterministic_action(
            expected_actions["actions"], name, action_id, "expected")
        central_patch.single_code_block(expected_action, "expected " + name)["byteCode"] = copy.deepcopy(
            central_patch.single_code_block(new_wrappers[name], "new " + name)["byteCode"])

    live_admin = central_patch.deterministic_action(
        live_actions["actions"], ADMIN_ACTION_NAME, ADMIN_ACTION_ID, "live admin") \
        if any(a.get("id") == ADMIN_ACTION_ID or a.get("name") == ADMIN_ACTION_NAME
               for a in live_actions["actions"]) else None
    imported_admin_block = central_patch.single_code_block(imported_admin, "new admin")
    if live_admin is None:
        admin_copy = copy.deepcopy(imported_admin)
        balance_index = next(i for i, a in enumerate(expected_actions["actions"])
                             if a.get("name") == "TipBot Balance Command")
        expected_actions["actions"].insert(balance_index + 1, admin_copy)
    else:
        live_admin_block = central_patch.single_code_block(live_admin, "live admin")
        if (live_admin.get("queue") != QUEUE_ID or live_admin.get("enabled") is not True
                or live_admin.get("concurrent") is not False
                or live_admin.get("triggers") != expected_admin_trigger()
                or live_admin_block.get("id") != ADMIN_SUBACTION_ID
                or live_admin_block.get("references") != [central_patch.MSCORLIB]):
            refuse("existing admin action differs from its deterministic queue/trigger/subAction contract")
        expected_admin = central_patch.deterministic_action(
            expected_actions["actions"], ADMIN_ACTION_NAME, ADMIN_ACTION_ID, "expected admin")
        central_patch.single_code_block(expected_admin, "expected admin")["byteCode"] = copy.deepcopy(
            imported_admin_block["byteCode"])

    live_admin_command = deterministic_command(
        live_commands["commands"], ADMIN_COMMAND_NAME, ADMIN_COMMAND_ID, required=False)
    conflicting_aliases = [c for c in live_commands["commands"]
                           if c.get("id") != ADMIN_COMMAND_ID
                           and any(line.strip().lower() == ADMIN_ALIAS.lower()
                                   for line in str(c.get("command", "")).splitlines())]
    if conflicting_aliases:
        refuse("another command already uses the !датьтипы alias")
    if live_admin_command is None:
        expected_commands["commands"].append(copy.deepcopy(imported_command))
    else:
        validate_admin_command(live_admin_command)
        # Preserve host-added metadata/cooldowns and other non-permission fields.
        deterministic_command(expected_commands["commands"], ADMIN_COMMAND_NAME, ADMIN_COMMAND_ID)

    # Prove that only approved code fields and exactly one admin action/command differ.
    before_redacted = copy.deepcopy(live_actions)
    after_redacted = copy.deepcopy(expected_actions)
    wrapper_ids = {action_id for action_id, _method in central_patch.WRAPPERS.values()}
    for redacted in (before_redacted, after_redacted):
        redacted["actions"] = [a for a in redacted["actions"] if a.get("id") != ADMIN_ACTION_ID]
        for action in redacted["actions"]:
            if action.get("id") == central_id:
                block = central_patch.single_code_block(action, "diff central")
                block["byteCode"] = block["references"] = "REDACTED"
            elif action.get("id") in wrapper_ids:
                central_patch.single_code_block(action, "diff wrapper")["byteCode"] = "REDACTED"
    if before_redacted != after_redacted:
        refuse("internal safety diff detected an actions.json mutation outside approved fields")
    if live_actions["queues"] != expected_actions["queues"]:
        refuse("queue mutation detected")
    before_other_commands = [c for c in live_commands["commands"] if c.get("id") != ADMIN_COMMAND_ID]
    after_other_commands = [c for c in expected_commands["commands"] if c.get("id") != ADMIN_COMMAND_ID]
    if before_other_commands != after_other_commands:
        refuse("an unrelated command or DonationAlerts setting would change")
    if ({k: v for k, v in live_commands.items() if k != "commands"}
            != {k: v for k, v in expected_commands.items() if k != "commands"}):
        refuse("commands.json root settings would change")
    if (sum(a.get("id") == ADMIN_ACTION_ID for a in expected_actions["actions"]) != 1
            or sum(c.get("id") == ADMIN_COMMAND_ID for c in expected_commands["commands"]) != 1):
        refuse("exactly one deterministic admin action and command are required")

    ensure_host_closed()
    timestamp = dt.datetime.now().strftime("%Y%m%d-%H%M%S-%f")
    suffix = BACKUP_SUFFIX + timestamp + ".bak"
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
    verified_actions = central_patch.read_json(ACTIONS)
    verified_commands = central_patch.read_json(COMMANDS)
    if (not raw_actions.startswith(codecs.BOM_UTF8) or not raw_commands.startswith(codecs.BOM_UTF8)
            or verified_actions != expected_actions or verified_commands != expected_commands):
        refuse(f"post-write verification failed; originals are at {actions_backup} and {commands_backup}")
    if actions_backup.read_bytes() != original_actions or commands_backup.read_bytes() != original_commands:
        refuse("backup verification failed")
    verified_admin = central_patch.deterministic_action(
        verified_actions["actions"], ADMIN_ACTION_NAME, ADMIN_ACTION_ID, "verified admin")
    if verified_admin.get("triggers") != expected_admin_trigger():
        refuse("post-write admin type-401 trigger verification failed")
    verified_command = deterministic_command(
        verified_commands["commands"], ADMIN_COMMAND_NAME, ADMIN_COMMAND_ID)
    validate_admin_command(verified_command)

    old_triggers = sum(len(a.get("triggers", [])) for a in live_actions["actions"])
    new_triggers = sum(len(a.get("triggers", [])) for a in verified_actions["actions"])
    print("Host closed checks: 2 passed; deterministic current profile/latest import verified")
    print("Central plus all existing seven wrappers updated; admin wrapper added/current: OK")
    print("Admin command: Basic/Start !датьтипы; native Allow groups Broadcaster, Moderator; no permitted users")
    print(f"Actions: {len(live_actions['actions'])} -> {len(verified_actions['actions'])}; "
          f"commands: {len(live_commands['commands'])} -> {len(verified_commands['commands'])}; "
          f"triggers: {old_triggers} -> {new_triggers}")
    print("Every unrelated action/command/trigger/timer/queue/DonationAlerts setting preserved")
    print(f"Atomic UTF-8 BOM writes and post-verification: OK. Backups: {actions_backup}; {commands_backup}")


if __name__ == "__main__":
    main()
