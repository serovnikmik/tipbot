#!/usr/bin/env python3
"""Patch the historical v2.0.7 central code/references and eight wrappers offline.

The Streamer.bot host must be closed. This one-off tool is deliberately fixed to
the legacy deterministic TipBot actions and never touches any other profile file.
Current v2.0.8 configured-profile additions are handled by update_tipbot.ps1.
"""
from __future__ import annotations

import base64
import codecs
import copy
import csv
import datetime as dt
import gzip
import hashlib
import json
import os
import shutil
import subprocess
import tempfile
from pathlib import Path

from adapter_isolation import validate_central_isolation, validate_minimal_wrapper

ROOT = Path(__file__).resolve().parent.parent
IMPORT = ROOT / "streamerbot" / "tipbot.sb"
IMPORT_SHA256 = ROOT / "streamerbot" / "tipbot.sb.sha256"
ACTIONS = Path(r"C:\TipStreamers.bot\app\data\actions.json")
HOST_LOCK = Path(r"C:\TipStreamers.bot\app\Streamer.bot.exe.lock")
MSCORLIB = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\mscorlib.dll"
FRAMEWORK = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
CENTRAL_REFERENCES = [MSCORLIB, FRAMEWORK + r"\System.dll", FRAMEWORK + r"\System.Core.dll"]
CENTRAL = ("TipBot Code", "46d839ea-2435-5e54-80a1-827f6706235a", "97f185b7-bb81-55ce-bc5b-1dfcf2f00e0b")
WRAPPERS = {
    "TipBot Chat Message": ("ee8f0f39-dde6-5617-ba16-8ba259d7b147", "ProcessChatMessage"),
    "TipBot Tip Command": ("0d3f039d-f47f-54ff-a099-f082db6c3788", "TipCommand"),
    "TipBot Balance Command": ("13e7152c-4e04-5d45-84e9-d30b1a5c4788", "BalanceCommand"),
    "TipBot Donation": ("46a99b45-42bc-5e5e-afc3-aac6872d5d0e", "ProcessDonation"),
    "TipBot Outbox Retry": ("743b71d6-b5bd-5ee7-93e9-bea196b5959f", "RetryOutbox"),
    "TipBot Startup": ("2f710dda-f930-5877-887b-8cb3dedeffef", "Startup"),
    "TipBot Online Backup": ("29c87511-f1b4-5e55-b3c0-d3ca34fd737b", "OnlineBackup"),
}
# Older command/admin migration patches intentionally operate on the original seven.
# This historical code-only patch also includes the v2.0.7 admin wrapper.
CURRENT_WRAPPERS = dict(WRAPPERS)
CURRENT_WRAPPERS["TipBot Admin Grant"] = (
    "a25d6603-0b4d-515c-96b5-e5280b3453c5", "AdminGrantCommand")
COMMAND_TRIGGERS = {"TipBot Tip Command", "TipBot Balance Command", "TipBot Admin Grant"}
REQUIRED_HOST_TRIGGERS = {"TipBot Chat Message", "TipBot Donation", "TipBot Startup"}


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


def decode_sb(data: bytes) -> dict:
    packed = base64.b64decode(data, validate=True)
    if packed[:4] != b"SBAE":
        raise ValueError("Missing SBAE header")
    result = json.loads(gzip.decompress(packed[4:]).decode("utf-8-sig"))
    if not isinstance(result, dict) or not isinstance(result.get("data"), dict):
        raise ValueError("Unexpected Streamer.bot import root")
    return result


def read_json(path: Path) -> dict:
    try:
        value = json.loads(path.read_text(encoding="utf-8-sig"))
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        refuse(f"cannot read valid JSON from {path}: {exc}")
    if not isinstance(value, dict):
        refuse(f"unexpected JSON root in {path}")
    return value


def single_code_block(action: dict, label: str) -> dict:
    blocks = [s for s in action.get("subActions", []) if s.get("type") == 99999]
    if len(blocks) != 1:
        refuse(f"{label} must contain exactly one C# subAction")
    return blocks[0]


def deterministic_action(actions: list[dict], name: str, action_id: str, label: str) -> dict:
    matches = [a for a in actions if a.get("id") == action_id or a.get("name") == name]
    if len(matches) != 1 or matches[0].get("id") != action_id or matches[0].get("name") != name:
        refuse(f"{label} action is missing/ambiguous or has wrong deterministic ID/name: {name} / {action_id}")
    return matches[0]


def embedded_source(block: dict, label: str) -> str:
    try:
        return base64.b64decode(block["byteCode"], validate=True).decode("utf-8-sig")
    except (KeyError, ValueError, UnicodeError) as exc:
        refuse(f"invalid embedded C# in {label}: {exc}")


def load_new_code() -> tuple[dict, dict[str, dict]]:
    try:
        import_bytes = IMPORT.read_bytes()
        fields = IMPORT_SHA256.read_text(encoding="ascii").strip().split()
    except OSError as exc:
        refuse(f"cannot read the legacy import/checksum: {exc}")
    if len(fields) != 2 or fields[1] != "tipbot.sb" or fields[0] != hashlib.sha256(import_bytes).hexdigest():
        refuse("tipbot.sb checksum mismatch")
    try:
        document = decode_sb(import_bytes)
    except (ValueError, json.JSONDecodeError, OSError, EOFError) as exc:
        refuse(f"invalid tipbot.sb: {exc}")
    if document.get("version") != 24 or document.get("exportedFrom") != "1.0.7":
        refuse("unexpected tipbot.sb schema/version")
    imported = document["data"].get("actions", [])
    imported_commands = document["data"].get("commands", [])
    if len(imported) != 9 or len(imported_commands) != 5:
        refuse("legacy v2.0.7 tipbot.sb must contain exactly 9 deterministic actions and 5 commands")

    central_name, central_id, central_subaction_id = CENTRAL
    central_action = deterministic_action(imported, central_name, central_id, "new")
    central_block = single_code_block(central_action, "new TipBot Code")
    if central_block.get("id") != central_subaction_id or central_block.get("name") != "TipBot Method Collection":
        refuse("new central C# subAction ID/name differs from the deterministic method collection")
    if central_block.get("references") != CENTRAL_REFERENCES:
        refuse("new central references are not the exact framework-only allowlist")
    try:
        validate_central_isolation(embedded_source(central_block, "new TipBot Code"))
    except ValueError as exc:
        refuse("new central adapter isolation/load-order validation failed: " + str(exc))

    wrappers = {}
    for name, (action_id, method) in CURRENT_WRAPPERS.items():
        action = deterministic_action(imported, name, action_id, "new")
        block = single_code_block(action, "new " + name)
        if block.get("references") != [MSCORLIB]:
            refuse(f"new wrapper does not have the exact mscorlib-only references: {name}")
        try:
            validate_minimal_wrapper(embedded_source(block, "new " + name), method)
        except ValueError as exc:
            refuse(f"new wrapper validation failed for {name}: {exc}")
        wrappers[name] = action
    return central_action, wrappers


def main() -> None:
    ensure_host_closed()
    new_central, new_wrappers = load_new_code()
    live = read_json(ACTIONS)
    if live.get("version") != 24 or not isinstance(live.get("actions"), list) or not isinstance(live.get("queues"), list):
        refuse("unexpected live actions.json schema; expected version 24 with actions/queues")

    expected = copy.deepcopy(live)
    central_name, central_id, central_subaction_id = CENTRAL
    live_central = deterministic_action(live["actions"], central_name, central_id, "live")
    if single_code_block(live_central, "live TipBot Code").get("id") != central_subaction_id:
        refuse("live central C# subAction ID differs; refusing to guess which block to patch")
    expected_central_action = deterministic_action(expected["actions"], central_name, central_id, "expected")
    expected_central = single_code_block(expected_central_action, "expected TipBot Code")
    imported_central = single_code_block(new_central, "new TipBot Code")
    central_fields_changed = 0
    for field in ("byteCode", "references"):
        if expected_central.get(field) != imported_central[field]:
            central_fields_changed += 1
        expected_central[field] = copy.deepcopy(imported_central[field])

    wrappers_changed = 0
    trigger_count_before = sum(len(a.get("triggers", [])) for a in live["actions"])
    for name, (action_id, _method) in CURRENT_WRAPPERS.items():
        live_action = deterministic_action(live["actions"], name, action_id, "live")
        if name in REQUIRED_HOST_TRIGGERS and not live_action.get("triggers"):
            refuse(f"required existing host trigger is absent on {name}; configure bindings before live patching")
        imported_action = new_wrappers[name]
        if name in COMMAND_TRIGGERS and live_action.get("triggers") != imported_action.get("triggers"):
            refuse(f"deterministic command trigger differs on {name}")
        live_block = single_code_block(live_action, "live " + name)
        imported_block = single_code_block(imported_action, "new " + name)
        if live_block.get("id") != imported_block.get("id"):
            refuse(f"C# subAction ID differs on {name}; refusing to guess which block to patch")
        if live_block.get("references") != imported_block.get("references"):
            refuse(f"C# references differ on {name}; wrappers must remain mscorlib-only")
        expected_action = deterministic_action(expected["actions"], name, action_id, "expected")
        expected_block = single_code_block(expected_action, "expected " + name)
        if expected_block.get("byteCode") != imported_block["byteCode"]:
            wrappers_changed += 1
        expected_block["byteCode"] = imported_block["byteCode"]

    # Semantic redaction proves that every trigger, queue, command reference,
    # timer-like payload, DonationAlerts action, and unrelated field is unchanged.
    before_redacted = copy.deepcopy(live)
    expected_redacted = copy.deepcopy(expected)
    wrapper_ids = {action_id for action_id, _ in CURRENT_WRAPPERS.values()}
    for document in (before_redacted, expected_redacted):
        for action in document["actions"]:
            if action.get("id") == central_id:
                block = single_code_block(action, "diff TipBot Code")
                block["byteCode"] = "REDACTED"
                block["references"] = "REDACTED"
            elif action.get("id") in wrapper_ids:
                single_code_block(action, "diff " + action["name"])["byteCode"] = "REDACTED"
    if before_redacted != expected_redacted:
        refuse("internal safety diff detected a mutation outside central byteCode/references and eight wrapper byteCode fields")
    if live["queues"] != expected["queues"]:
        refuse("queue mutation detected")
    trigger_count_after = sum(len(a.get("triggers", [])) for a in expected["actions"])
    if trigger_count_before != trigger_count_after:
        refuse("trigger count changed")

    ensure_host_closed()
    timestamp = dt.datetime.now().strftime("%Y%m%d-%H%M%S-%f")
    backup = ACTIONS.with_name(ACTIONS.name + ".pre-tipbot-central-reflection-" + timestamp + ".bak")
    shutil.copy2(ACTIONS, backup)
    payload = codecs.BOM_UTF8 + json.dumps(
        expected, ensure_ascii=False, separators=(",", ":")
    ).encode("utf-8")
    temporary = None
    try:
        fd, temporary_name = tempfile.mkstemp(prefix=".actions-", suffix=".tmp", dir=str(ACTIONS.parent))
        temporary = Path(temporary_name)
        with os.fdopen(fd, "wb") as stream:
            stream.write(payload)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, ACTIONS)
        temporary = None
    finally:
        if temporary is not None:
            temporary.unlink(missing_ok=True)

    try:
        raw = ACTIONS.read_bytes()
    except OSError as exc:
        refuse(f"post-write read failed: {exc}; original is preserved at {backup}")
    verified = read_json(ACTIONS)
    if not raw.startswith(codecs.BOM_UTF8) or verified != expected:
        refuse(f"post-write verification failed; original is preserved at {backup}")
    verified_central_action = deterministic_action(verified["actions"], central_name, central_id, "verified")
    verified_central = single_code_block(verified_central_action, "verified TipBot Code")
    for field in ("byteCode", "references"):
        if verified_central.get(field) != imported_central[field]:
            refuse(f"post-write central {field} verification failed; original is at {backup}")
    for name, (action_id, _method) in CURRENT_WRAPPERS.items():
        action = deterministic_action(verified["actions"], name, action_id, "verified")
        if single_code_block(action, "verified " + name)["byteCode"] != single_code_block(
                new_wrappers[name], "source " + name)["byteCode"]:
            refuse(f"post-write wrapper verification failed: {name}; original is at {backup}")

    print("Host closed checks: 2 passed; live schema: 24; deterministic actions verified: 9/9")
    print(f"Central byteCode/references changed: {central_fields_changed}/2; verified after write: 2/2")
    print(f"Wrapper byteCode changed: {wrappers_changed}; already current: {8 - wrappers_changed}; verified after write: 8/8")
    print(f"Actions preserved: {len(live['actions'])}; queues preserved: {len(live['queues'])}; triggers preserved: {trigger_count_after}")
    print("Commands, timers, all triggers, and central DonationAlerts code were not modified.")
    print(f"UTF-8 BOM actions.json written atomically. Backup: {backup}")


if __name__ == "__main__":
    main()
