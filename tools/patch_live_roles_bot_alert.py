#!/usr/bin/env python3
"""Closed-host patch for admin authorization, explicit bot chat, and pending alerts.

Only TipBot central byteCode/references, all eight TipBot wrapper byteCode fields,
and DonationAlerts central byteCode are replaced from the deterministic imports.
Every other profile field/file is preserved. Live C:\\Streamer.bot is never used
by the disposable fixture test.
"""
from __future__ import annotations

import codecs
import copy
import datetime as dt
import shutil
from pathlib import Path

import patch_live_central_reflection as central_patch
import patch_live_da_oauth as da_patch
from adapter_isolation import validate_minimal_wrapper
from patch_live_commands_and_chat import write_json_atomic

ROOT = Path(__file__).resolve().parent.parent
ACTIONS = Path(r"C:\TipStreamers.bot\app\data\actions.json")
HOST_LOCK = Path(r"C:\TipStreamers.bot\app\Streamer.bot.exe.lock")
BACKUP_SUFFIX = ".pre-tipbot-roles-bot-alert-"
ADMIN_NAME = "TipBot Admin Grant"
ADMIN_ID = "a25d6603-0b4d-515c-96b5-e5280b3453c5"
ADMIN_METHOD = "AdminGrantCommand"


def refuse(message: str) -> None:
    raise SystemExit("REFUSED: " + message)


def ensure_host_closed() -> None:
    central_patch.HOST_LOCK = HOST_LOCK
    central_patch.ensure_host_closed()


def load_new_actions() -> tuple[dict, dict[str, dict], dict]:
    central, wrappers = central_patch.load_new_code()
    document = central_patch.decode_sb(central_patch.IMPORT.read_bytes())
    admin = central_patch.deterministic_action(document["data"]["actions"], ADMIN_NAME, ADMIN_ID, "new admin")
    block = central_patch.single_code_block(admin, "new admin")
    if block.get("references") != [central_patch.MSCORLIB]:
        refuse("new admin wrapper references differ")
    try:
        validate_minimal_wrapper(central_patch.embedded_source(block, "new admin"), ADMIN_METHOD)
    except ValueError as exc:
        refuse("new admin wrapper validation failed: " + str(exc))
    wrappers = dict(wrappers)
    wrappers[ADMIN_NAME] = admin
    return central, wrappers, da_patch.load_new_action()


def main() -> None:
    ensure_host_closed()
    new_central, new_wrappers, new_da = load_new_actions()
    live = central_patch.read_json(ACTIONS)
    if live.get("version") != 24 or not isinstance(live.get("actions"), list) or not isinstance(live.get("queues"), list):
        refuse("unexpected actions.json schema; expected version 24 with actions/queues")
    expected = copy.deepcopy(live)

    live_central = central_patch.deterministic_action(
        live["actions"], central_patch.CENTRAL[0], central_patch.CENTRAL[1], "live")
    if central_patch.single_code_block(live_central, "live central").get("id") != central_patch.CENTRAL[2]:
        refuse("live central subAction ID differs")
    imported_central = central_patch.single_code_block(new_central, "new central")
    expected_central = central_patch.single_code_block(central_patch.deterministic_action(
        expected["actions"], central_patch.CENTRAL[0], central_patch.CENTRAL[1], "expected"), "expected central")
    for field in ("byteCode", "references"):
        expected_central[field] = copy.deepcopy(imported_central[field])

    command_triggers = set(central_patch.COMMAND_TRIGGERS) | {ADMIN_NAME}
    for name, (action_id, _method) in list(central_patch.WRAPPERS.items()) + [(ADMIN_NAME, (ADMIN_ID, ADMIN_METHOD))]:
        live_action = central_patch.deterministic_action(live["actions"], name, action_id, "live")
        imported_action = new_wrappers[name]
        if name in central_patch.REQUIRED_HOST_TRIGGERS and not live_action.get("triggers"):
            refuse(f"required existing host trigger is absent on {name}")
        if name in command_triggers and live_action.get("triggers") != imported_action.get("triggers"):
            refuse(f"deterministic command trigger differs on {name}")
        live_block = central_patch.single_code_block(live_action, "live " + name)
        imported_block = central_patch.single_code_block(imported_action, "new " + name)
        if (live_block.get("id") != imported_block.get("id")
                or live_block.get("references") != imported_block.get("references")):
            refuse(f"live wrapper subAction ID/references differ on {name}")
        expected_block = central_patch.single_code_block(central_patch.deterministic_action(
            expected["actions"], name, action_id, "expected"), "expected " + name)
        expected_block["byteCode"] = copy.deepcopy(imported_block["byteCode"])

    live_da = da_patch.matching_action(live["actions"], new_da, "live")
    imported_da = da_patch.single_code_block(new_da, "new DonationAlerts")
    live_da_block = da_patch.single_code_block(live_da, "live DonationAlerts")
    if live_da_block.get("id") != imported_da.get("id"):
        refuse("live DonationAlerts C# subAction ID differs")
    expected_da = da_patch.single_code_block(da_patch.matching_action(
        expected["actions"], new_da, "expected"), "expected DonationAlerts")
    expected_da["byteCode"] = copy.deepcopy(imported_da["byteCode"])

    # A semantic redaction proves that no ID, trigger, command reference, timer,
    # queue, permission, reference (except TipBot central), or other field changes.
    before_redacted = copy.deepcopy(live)
    after_redacted = copy.deepcopy(expected)
    wrapper_ids = {action_id for action_id, _method in central_patch.WRAPPERS.values()} | {ADMIN_ID}
    for document in (before_redacted, after_redacted):
        for action in document["actions"]:
            if action.get("id") == central_patch.CENTRAL[1]:
                block = central_patch.single_code_block(action, "diff central")
                block["byteCode"] = block["references"] = "REDACTED"
            elif action.get("id") in wrapper_ids:
                central_patch.single_code_block(action, "diff wrapper")["byteCode"] = "REDACTED"
            elif action.get("id") == new_da.get("id"):
                da_patch.single_code_block(action, "diff DonationAlerts")["byteCode"] = "REDACTED"
    if before_redacted != after_redacted:
        refuse("internal safety diff detected a mutation outside the approved code fields")
    if live["queues"] != expected["queues"]:
        refuse("queue mutation detected")
    trigger_count = sum(len(a.get("triggers", [])) for a in live["actions"])
    if trigger_count != sum(len(a.get("triggers", [])) for a in expected["actions"]):
        refuse("trigger count changed")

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
    for name, (action_id, _method) in list(central_patch.WRAPPERS.items()) + [(ADMIN_NAME, (ADMIN_ID, ADMIN_METHOD))]:
        verified_block = central_patch.single_code_block(central_patch.deterministic_action(
            verified["actions"], name, action_id, "verified"), "verified " + name)
        if verified_block["byteCode"] != central_patch.single_code_block(new_wrappers[name], "source " + name)["byteCode"]:
            refuse(f"post-write wrapper verification failed: {name}")
    verified_da = da_patch.single_code_block(da_patch.matching_action(
        verified["actions"], new_da, "verified"), "verified DonationAlerts")
    if verified_da["byteCode"] != imported_da["byteCode"]:
        refuse("post-write DonationAlerts verification failed")

    print("Host closed checks: 2 passed; both deterministic imports and all target IDs verified")
    print("TipBot central byteCode/references, eight wrappers, DonationAlerts central byteCode: updated/verified")
    print(f"Actions preserved: {len(live['actions'])}; queues preserved: {len(live['queues'])}; triggers preserved: {trigger_count}")
    print("Every ID, command, permission, trigger, timer, queue, and unrelated field/file preserved")
    print(f"Atomic UTF-8 BOM write and byte-exact backup verified: {backup}")


if __name__ == "__main__":
    main()
