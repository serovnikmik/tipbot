#!/usr/bin/env python3
"""Patch only the imported DonationAlerts OAuth C# in a closed host profile.

The live target is fixed to C:\\Streamer.bot\\data\\actions.json. The operator
must close Streamer.bot; this tool never stops/starts it or touches other files.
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

ROOT = Path(__file__).resolve().parent.parent
IMPORT = ROOT / "streamerbot" / "install.patched.sb"
IMPORT_SHA256 = ROOT / "streamerbot" / "install.patched.sb.sha256"
ACTIONS = Path(r"C:\TipStreamers.bot\app\data\actions.json")
HOST_LOCK = Path(r"C:\TipStreamers.bot\app\Streamer.bot.exe.lock")
ACTION_NAME = "-- DonationAlerts Code"
CODE_NAME = "DonationAlert Method Collection"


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
    blocks = [
        s for s in action.get("subActions", [])
        if s.get("type") == 99999 and s.get("name") == CODE_NAME
    ]
    if len(blocks) != 1:
        refuse(f"{label} must contain exactly one named {CODE_NAME} C# subAction")
    return blocks[0]


def imported_action(document: dict) -> dict:
    matches = [a for a in document["data"].get("actions", []) if a.get("name") == ACTION_NAME]
    if len(matches) != 1:
        refuse("patched import must contain exactly one main DonationAlerts action")
    return matches[0]


def matching_action(actions: list[dict], source_action: dict, label: str) -> dict:
    action_id = source_action.get("id")
    matches = [a for a in actions if a.get("id") == action_id or a.get("name") == ACTION_NAME]
    if len(matches) != 1 or matches[0].get("id") != action_id or matches[0].get("name") != ACTION_NAME:
        refuse(f"{label} main DonationAlerts action is missing/ambiguous or has a different ID")
    return matches[0]


def load_new_action() -> dict:
    try:
        import_bytes = IMPORT.read_bytes()
        fields = IMPORT_SHA256.read_text(encoding="ascii").strip().split()
    except OSError as exc:
        refuse(f"cannot read the patched import/checksum: {exc}")
    if (len(fields) != 2 or fields[1] != "install.patched.sb" or
            fields[0] != hashlib.sha256(import_bytes).hexdigest()):
        refuse("install.patched.sb checksum mismatch")
    try:
        document = decode_sb(import_bytes)
    except (ValueError, json.JSONDecodeError, OSError, EOFError) as exc:
        refuse(f"invalid install.patched.sb: {exc}")
    if document.get("version") != 24 or document.get("exportedFrom") != "1.0.7":
        refuse("unexpected patched import schema/version")
    action = imported_action(document)
    block = single_code_block(action, "new DonationAlerts code")
    if block.get("precompile") is not True or not isinstance(block.get("references"), list):
        refuse("patched import must retain precompile and an explicit reference list")
    try:
        base64.b64decode(block["byteCode"], validate=True).decode("utf-8-sig")
    except (KeyError, ValueError, UnicodeError) as exc:
        refuse(f"invalid patched DonationAlerts C#: {exc}")
    return action


def main() -> None:
    ensure_host_closed()
    new_action = load_new_action()
    imported_block = single_code_block(new_action, "new DonationAlerts code")
    live = read_json(ACTIONS)
    if live.get("version") != 24 or not isinstance(live.get("actions"), list) or not isinstance(live.get("queues"), list):
        refuse("unexpected live actions.json schema; expected version 24 with actions/queues")

    live_action = matching_action(live["actions"], new_action, "live")
    live_block = single_code_block(live_action, "live DonationAlerts code")
    if live_block.get("id") != imported_block.get("id"):
        refuse("live DonationAlerts C# subAction ID differs; refusing to guess which block to patch")

    expected = copy.deepcopy(live)
    expected_action = matching_action(expected["actions"], new_action, "expected")
    expected_block = single_code_block(expected_action, "expected DonationAlerts code")
    code_changed = expected_block.get("byteCode") != imported_block["byteCode"]
    expected_block["byteCode"] = imported_block["byteCode"]

    # Only this exact byteCode may differ. This covers all action/subAction IDs,
    # precompile/references, triggers, queues, TipBot code, and timer-like payloads.
    before_redacted = copy.deepcopy(live)
    expected_redacted = copy.deepcopy(expected)
    for document in (before_redacted, expected_redacted):
        action = matching_action(document["actions"], new_action, "diff")
        single_code_block(action, "diff DonationAlerts code")["byteCode"] = "REDACTED"
    if before_redacted != expected_redacted:
        refuse("internal safety diff detected a mutation outside DonationAlerts central byteCode")
    for field in ("precompile", "references", "id", "name"):
        if expected_block.get(field) != live_block.get(field):
            refuse(f"DonationAlerts {field} would change")
    trigger_count = sum(len(a.get("triggers", [])) for a in live["actions"])
    if live["queues"] != expected["queues"] or trigger_count != sum(
            len(a.get("triggers", [])) for a in expected["actions"]):
        refuse("queue/trigger mutation detected")

    ensure_host_closed()
    timestamp = dt.datetime.now().strftime("%Y%m%d-%H%M%S-%f")
    backup = ACTIONS.with_name(ACTIONS.name + ".pre-da-oauth-" + timestamp + ".bak")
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
    verified_action = matching_action(verified["actions"], new_action, "verified")
    verified_block = single_code_block(verified_action, "verified DonationAlerts code")
    if verified_block.get("byteCode") != imported_block["byteCode"]:
        refuse(f"post-write byteCode verification failed; original is at {backup}")
    for field in ("precompile", "references", "id", "name"):
        if verified_block.get(field) != live_block.get(field):
            refuse(f"post-write {field} preservation failed; original is at {backup}")

    print("Host closed checks: 2 passed; patched import checksum/schema and target IDs: OK")
    print("DonationAlerts central byteCode changed: " + ("yes" if code_changed else "no (already current)"))
    print(f"Actions preserved: {len(live['actions'])}; queues preserved: {len(live['queues'])}; triggers preserved: {trigger_count}")
    print("Precompile/references, every other action, TipBot code, commands, and timers were not modified.")
    print(f"UTF-8 BOM actions.json written atomically and verified. Backup: {backup}")


if __name__ == "__main__":
    main()
