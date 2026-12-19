#!/usr/bin/env python3
"""Closed-host patch for native Streamer.bot TipBot chat responses.

The fixed target is the current 13-action C:\\Streamer.bot profile. Only TipBot
central/wrapper code and the three intended native response tails are changed.
The disposable fixture redirects every host path; this module is never a live test.
"""
from __future__ import annotations

import codecs
import copy
import datetime as dt
import shutil
from pathlib import Path

import patch_live_central_reflection as central_patch
from native_chat_schema import LEGACY_RESPONSE_ACTIONS as RESPONSE_ACTIONS, native_chat_response, native_response_guard
from patch_live_commands_and_chat import write_json_atomic

ACTIONS = Path(r"C:\TipStreamers.bot\app\data\actions.json")
HOST_LOCK = Path(r"C:\TipStreamers.bot\app\Streamer.bot.exe.lock")
BACKUP_SUFFIX = ".pre-tipbot-native-chat-"


def refuse(message: str) -> None:
    raise SystemExit("REFUSED: " + message)


def ensure_host_closed() -> None:
    central_patch.HOST_LOCK = HOST_LOCK
    central_patch.ensure_host_closed()


def native_tail(action_name: str) -> list[dict]:
    return [native_response_guard(action_name), native_chat_response(action_name)]


def validate_native_tail(action: dict, label: str) -> None:
    expected = native_tail(action["name"])
    if action.get("subActions", [])[1:] != expected:
        refuse(f"{label} native empty-response guard/type-10 fields or indexes differ")


def load_latest_import() -> tuple[dict, dict[str, dict]]:
    central, wrappers = central_patch.load_new_code()
    if len(central.get("subActions", [])) != 1:
        refuse("new central action must remain code-only")
    for name, action in wrappers.items():
        if name in RESPONSE_ACTIONS:
            validate_native_tail(action, "new " + name)
        elif len(action.get("subActions", [])) != 1:
            refuse("new non-response wrapper must remain code-only: " + name)
    return central, wrappers


def validate_current_action(live: dict, imported: dict, name: str) -> None:
    if live.get("queue") != imported.get("queue"):
        refuse(f"current TipBot queue differs on {name}")
    if name in central_patch.REQUIRED_HOST_TRIGGERS and not live.get("triggers"):
        refuse(f"required existing host trigger is absent on {name}")
    if name in central_patch.COMMAND_TRIGGERS and live.get("triggers") != imported.get("triggers"):
        refuse(f"deterministic command trigger differs on {name}")
    live_block = central_patch.single_code_block(live, "live " + name)
    imported_block = central_patch.single_code_block(imported, "new " + name)
    if (live_block.get("id") != imported_block.get("id")
            or live_block.get("references") != imported_block.get("references")
            or live_block.get("index") != 0):
        refuse(f"current wrapper C# ID/references/index differ on {name}")
    expected_count = 3 if name in RESPONSE_ACTIONS else 1
    if len(live.get("subActions", [])) not in ((1, 3) if name in RESPONSE_ACTIONS else (1,)):
        refuse(f"unexpected current subAction layout on {name}; refusing to remove unrelated data")
    if len(live["subActions"]) == expected_count and name in RESPONSE_ACTIONS:
        validate_native_tail(live, "live " + name)


def validate_current_profile(live: dict, new_central: dict, new_wrappers: dict[str, dict]) -> None:
    if (live.get("version") != 24 or not isinstance(live.get("actions"), list)
            or not isinstance(live.get("queues"), list)):
        refuse("unexpected actions.json schema; expected version 24 with actions/queues")
    if len(live["actions"]) != 13:
        refuse(f"current profile must contain exactly 13 actions, found {len(live['actions'])}")
    if sum(len(a.get("triggers", [])) for a in live["actions"]) != 13:
        refuse("current profile must contain exactly 13 triggers")
    live_central = central_patch.deterministic_action(
        live["actions"], central_patch.CENTRAL[0], central_patch.CENTRAL[1], "live")
    if (len(live_central.get("subActions", [])) != 1
            or central_patch.single_code_block(live_central, "live central").get("id")
            != central_patch.CENTRAL[2]):
        refuse("live central must contain only its deterministic C# block")
    for name, (action_id, _method) in central_patch.CURRENT_WRAPPERS.items():
        live_action = central_patch.deterministic_action(live["actions"], name, action_id, "live")
        validate_current_action(live_action, new_wrappers[name], name)


def main() -> None:
    ensure_host_closed()
    new_central, new_wrappers = load_latest_import()
    live = central_patch.read_json(ACTIONS)
    validate_current_profile(live, new_central, new_wrappers)
    expected = copy.deepcopy(live)

    expected_central_action = central_patch.deterministic_action(
        expected["actions"], central_patch.CENTRAL[0], central_patch.CENTRAL[1], "expected")
    expected_central = central_patch.single_code_block(expected_central_action, "expected central")
    imported_central = central_patch.single_code_block(new_central, "new central")
    for field in ("byteCode", "references"):
        expected_central[field] = copy.deepcopy(imported_central[field])

    responses_before = 0
    for name, (action_id, _method) in central_patch.CURRENT_WRAPPERS.items():
        live_action = central_patch.deterministic_action(live["actions"], name, action_id, "live")
        responses_before += sum(s.get("type") == 10 for s in live_action["subActions"])
        expected_action = central_patch.deterministic_action(
            expected["actions"], name, action_id, "expected")
        expected_block = central_patch.single_code_block(expected_action, "expected " + name)
        imported_block = central_patch.single_code_block(new_wrappers[name], "new " + name)
        expected_block["byteCode"] = copy.deepcopy(imported_block["byteCode"])
        if name in RESPONSE_ACTIONS:
            expected_action["subActions"] = [expected_block] + copy.deepcopy(native_tail(name))

    # Normalize only approved fields/tails in both copies. Any other mutation,
    # including triggers, timers, queues, commands or DonationAlerts, fails here.
    before_redacted = copy.deepcopy(live)
    after_redacted = copy.deepcopy(expected)
    wrapper_ids = {action_id for action_id, _method in central_patch.CURRENT_WRAPPERS.values()}
    for document in (before_redacted, after_redacted):
        for action in document["actions"]:
            if action.get("id") == central_patch.CENTRAL[1]:
                block = central_patch.single_code_block(action, "diff central")
                block["byteCode"] = block["references"] = "REDACTED"
            elif action.get("id") in wrapper_ids:
                block = central_patch.single_code_block(action, "diff wrapper")
                block["byteCode"] = "REDACTED"
                if action["name"] in RESPONSE_ACTIONS:
                    action["subActions"] = [block]
    if before_redacted != after_redacted:
        refuse("internal safety diff detected a mutation outside approved code/native response fields")
    if live["queues"] != expected["queues"]:
        refuse("queue mutation detected")
    if ([a.get("triggers") for a in live["actions"]]
            != [a.get("triggers") for a in expected["actions"]]):
        refuse("trigger mutation detected")

    ensure_host_closed()
    timestamp = dt.datetime.now().strftime("%Y%m%d-%H%M%S-%f")
    backup = ACTIONS.with_name(ACTIONS.name + BACKUP_SUFFIX + timestamp + ".bak")
    original = ACTIONS.read_bytes()
    shutil.copy2(ACTIONS, backup)
    write_json_atomic(ACTIONS, expected)

    raw = ACTIONS.read_bytes()
    verified = central_patch.read_json(ACTIONS)
    if not raw.startswith(codecs.BOM_UTF8) or verified != expected:
        refuse(f"post-write verification failed; original is preserved at {backup}")
    if backup.read_bytes() != original:
        refuse("backup verification failed")
    verified_central = central_patch.single_code_block(central_patch.deterministic_action(
        verified["actions"], central_patch.CENTRAL[0], central_patch.CENTRAL[1], "verified"), "verified central")
    if any(verified_central.get(field) != imported_central[field] for field in ("byteCode", "references")):
        refuse("post-write central verification failed")
    response_count = 0
    for name, (action_id, _method) in central_patch.CURRENT_WRAPPERS.items():
        action = central_patch.deterministic_action(verified["actions"], name, action_id, "verified")
        block = central_patch.single_code_block(action, "verified " + name)
        if block["byteCode"] != central_patch.single_code_block(new_wrappers[name], "source " + name)["byteCode"]:
            refuse(f"post-write wrapper verification failed: {name}")
        native = [s for s in action["subActions"] if s.get("type") == 10]
        if name in RESPONSE_ACTIONS:
            validate_native_tail(action, "verified " + name)
            response_count += len(native)
        elif native or len(action["subActions"]) != 1:
            refuse(f"unexpected native response appeared on {name}")
    if response_count != 3 or len(verified["actions"]) != 13:
        refuse("post-write action/native response count verification failed")

    print("Host closed checks: 2 passed; current 13-action/13-trigger profile and latest import verified")
    print("Central plus all eight wrappers updated; every wrapper returns true after ExecuteMethod")
    print(f"Native type-10 responses: {responses_before} -> 3; exactly one each on Tip/Balance/Admin Grant")
    print("Each response uses %tipBotResponse%, bot=true, fallback=false, pin=false and an empty-response Break guard")
    print("All other TipBot actions remain code-only; every unrelated action/trigger/timer/queue/DA setting preserved")
    print(f"Atomic UTF-8 BOM write and byte-exact backup verified: {backup}")


if __name__ == "__main__":
    main()
