#!/usr/bin/env python3
"""Build and semantically validate the separate, deterministic TipBot import."""
from __future__ import annotations

import base64
import hashlib
import json
import re
import uuid
from pathlib import Path

from adapter_isolation import validate_central_isolation, validate_minimal_wrapper
from build_patched_sb import decode_sb, encode_sb, normalized, sha256
from native_chat_schema import RESPONSE_ACTIONS, native_chat_response, native_response_guard

ROOT = Path(__file__).resolve().parent.parent
VERSION = (ROOT / "VERSION").read_text(encoding="ascii").strip()
if not re.fullmatch(r"\d+\.\d+\.\d+", VERSION):
    raise SystemExit("VERSION must contain strict X.Y.Z SemVer")
STREAMERBOT = ROOT / "streamerbot"
OUTPUT = STREAMERBOT / "tipbot.sb"
PATCHED = STREAMERBOT / "install.patched.sb"
EXPECTED_PATCHED_SHA256 = "9e18dd50fd632eef7ba11b019fe2c405b47f29356690ddde2b3745bc74b6611d"
QUEUE_NAME = "TipBot State"
METHOD_COLLECTION = "TipBot Method Collection"
WRAPPER_SOURCES = {
    "TipBot Chat Message": "ChatMessageAction.cs",
    "TipBot Tip Command": "TipCommandAction.cs",
    "TipBot Balance Command": "BalanceCommandAction.cs",
    "TipBot Admin Grant": "AdminGrantAction.cs",
    "TipBot Block Tips": "BlockTipsAction.cs",
    "TipBot Unblock Tips": "UnblockTipsAction.cs",
    "TipBot Donation": "DonationAction.cs",
    "TipBot Outbox Retry": "OutboxRetryAction.cs",
    "TipBot Startup": "StartupAction.cs",
    "TipBot Online Backup": "BackupAction.cs",
}
WRAPPER_METHODS = {
    "TipBot Chat Message": "ProcessChatMessage",
    "TipBot Tip Command": "TipCommand",
    "TipBot Balance Command": "BalanceCommand",
    "TipBot Admin Grant": "AdminGrantCommand",
    "TipBot Block Tips": "BlockTipsCommand",
    "TipBot Unblock Tips": "UnblockTipsCommand",
    "TipBot Donation": "ProcessDonation",
    "TipBot Outbox Retry": "RetryOutbox",
    "TipBot Startup": "Startup",
    "TipBot Online Backup": "OnlineBackup",
}
NAMESPACE = uuid.UUID("bd28352d-b7e4-4b4a-b4a0-3ae095c7d998")
MSCORLIB = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\mscorlib.dll"
FRAMEWORK = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319"


def fixed_id(kind: str, name: str) -> str:
    return str(uuid.uuid5(NAMESPACE, kind + ":" + name))


def code_block(name: str, source_name: str, central: bool = False) -> dict:
    references = [MSCORLIB]
    if central:
        references += [
            FRAMEWORK + r"\System.dll",
            FRAMEWORK + r"\System.Core.dll",
        ]
    source = (STREAMERBOT / source_name).read_text(encoding="utf-8-sig")
    return {
        "name": METHOD_COLLECTION if central else "",
        "description": "",
        "references": references,
        "precompile": central,
        "delayStart": False,
        "saveResultToVariable": False,
        "saveToVariable": "",
        "byteCode": base64.b64encode((normalized(source) + "\r\n").encode("utf-8")).decode("ascii"),
        "id": fixed_id("code", name),
        "weight": 0.0,
        "type": 99999,
        "parentId": None,
        "enabled": True,
        "index": 0,
    }


def action(name: str, source_name: str, queue_id: str, central: bool = False) -> dict:
    action_id = fixed_id("action", name)
    return {
        "id": action_id,
        "queue": queue_id,
        "enabled": True,
        "excludeFromHistory": name == "TipBot Chat Message",
        "excludeFromPending": name == "TipBot Chat Message",
        "name": name,
        "group": "TipBot",
        "alwaysRun": False,
        "randomAction": False,
        "concurrent": False,
        "collapsedGroups": [],
        "triggers": [],
        "subActions": [code_block(name, source_name, central)] + (
            [native_response_guard(name), native_chat_response(name)]
            if name in RESPONSE_ACTIONS else []
        ),
    }


def build() -> dict:
    queue_id = fixed_id("queue", QUEUE_NAME)
    definitions = [
        ("TipBot Code", "TipBotAdapter.cs", True),
        ("TipBot Chat Message", "ChatMessageAction.cs", False),
        ("TipBot Tip Command", "TipCommandAction.cs", False),
        ("TipBot Balance Command", "BalanceCommandAction.cs", False),
        ("TipBot Admin Grant", "AdminGrantAction.cs", False),
        ("TipBot Block Tips", "BlockTipsAction.cs", False),
        ("TipBot Unblock Tips", "UnblockTipsAction.cs", False),
        ("TipBot Donation", "DonationAction.cs", False),
        ("TipBot Outbox Retry", "OutboxRetryAction.cs", False),
        ("TipBot Startup", "StartupAction.cs", False),
        ("TipBot Online Backup", "BackupAction.cs", False),
    ]
    return {
        "meta": {
            "name": "TipBot thin adapters",
            "author": "local",
            "version": VERSION,
            "description": "Import after install.patched.sb. Host trigger/timer bindings are documented in streamerbot/README.md.",
            "autoRunAction": None,
            "minimumVersion": None,
        },
        "version": 24,
        "exportedFrom": "1.0.7",
        # Streamer.bot 1.0.7 can reject an import whose minimumVersion equals
        # the running version. Use the same accepted baseline as the upstream
        # 1.0.7 integration; schema/exportedFrom still explicitly remain 1.0.7.
        "minimumVersion": "1.0.0-alpha.1",
        "data": {
            "actions": [action(n, s, queue_id, central) for n, s, central in definitions],
            "queues": [{"id": queue_id, "blocking": True, "name": QUEUE_NAME}],
            "commands": [],
            "websocketServers": [],
            "websocketClients": [],
            "timers": [],
        },
    }


def validate(document: dict, output_bytes: bytes) -> None:
    if decode_sb(encode_sb(document)) != document or decode_sb(output_bytes) != document:
        raise SystemExit("TipBot .sb semantic round-trip failed")
    if document["version"] != 24 or document["exportedFrom"] != "1.0.7":
        raise SystemExit("Unexpected import version")
    if document["minimumVersion"] != "1.0.0-alpha.1" or document["meta"]["minimumVersion"] is not None:
        raise SystemExit("Import must use the accepted 1.0.0-alpha.1 baseline and null meta minimum")
    data = document["data"]
    if data["timers"] or data["websocketClients"] or data["websocketServers"]:
        raise SystemExit("Safe import must not invent timers or sockets")
    if len(data["queues"]) != 1 or data["queues"][0]["blocking"] is not True:
        raise SystemExit("Exactly one blocking TipBot State queue is required")
    queue_id = data["queues"][0]["id"]
    if len(data["actions"]) != 11 or data["commands"]:
        raise SystemExit("Unexpected action/command count; expected eleven actions and zero native commands")
    if any(a["queue"] != queue_id or a["concurrent"] for a in data["actions"]):
        raise SystemExit("Every adapter action must be sequential on TipBot State")

    by_name = {a["name"]: a for a in data["actions"]}
    if len(by_name) != len(data["actions"]):
        raise SystemExit("Duplicate action names")
    for a in data["actions"]:
        expected_types = [99999, 120, 10] if a["name"] in RESPONSE_ACTIONS else [99999]
        if [s["type"] for s in a["subActions"]] != expected_types:
            raise SystemExit("Unexpected C#/native response subAction layout: " + a["name"])
        if a["name"] in RESPONSE_ACTIONS:
            if (a["subActions"][1] != native_response_guard(a["name"])
                    or a["subActions"][2] != native_chat_response(a["name"])):
                raise SystemExit("Native empty-response guard/send fields differ: " + a["name"])
        if a["triggers"]:
            raise SystemExit("Import actions must be unbound; host triggers are configured manually")
    if RESPONSE_ACTIONS != {"TipBot Chat Message"}:
        raise SystemExit("TipBot Chat Message must be the sole native response dispatcher")

    central = by_name["TipBot Code"]["subActions"][0]
    if central["name"] != METHOD_COLLECTION or central["precompile"] is not True:
        raise SystemExit("Named precompiled method collection missing")
    expected_central_references = [
        MSCORLIB, FRAMEWORK + r"\System.dll", FRAMEWORK + r"\System.Core.dll",
    ]
    if central["references"] != expected_central_references:
        raise SystemExit("Central references must contain only the required framework assemblies")
    if any(ref.lower().endswith(("tipbot.dll", "system.data.sqlite.dll", "e_sqlite3.dll", "microsoft.csharp.dll"))
           for ref in central["references"]):
        raise SystemExit("Central must not reference TipBot, SQLite, native SQLite, or Microsoft.CSharp")

    for a in data["actions"]:
        source_name = "TipBotAdapter.cs" if a["name"] == "TipBot Code" else WRAPPER_SOURCES[a["name"]]
        block = a["subActions"][0]
        if a["name"] != "TipBot Code" and block["references"] != [MSCORLIB]:
            raise SystemExit("Thin wrappers must not reference TipBot or SQLite assemblies: " + a["name"])
        embedded = base64.b64decode(block["byteCode"], validate=True).decode("utf-8-sig")
        source = (STREAMERBOT / source_name).read_text(encoding="utf-8-sig")
        if normalized(embedded) != normalized(source):
            raise SystemExit("Embedded C# differs from " + source_name)
        try:
            if a["name"] == "TipBot Code":
                validate_central_isolation(embedded)
            else:
                validate_minimal_wrapper(embedded, WRAPPER_METHODS[a["name"]])
        except ValueError as exc:
            raise SystemExit(str(exc))

    ids = []
    ids.extend(q["id"] for q in data["queues"])
    ids.extend(c["id"] for c in data["commands"])

    def collect_subaction_ids(subactions: list[dict]) -> None:
        for subaction in subactions:
            ids.append(subaction["id"])
            collect_subaction_ids(subaction.get("subActions", []))

    for a in data["actions"]:
        ids.append(a["id"])
        collect_subaction_ids(a["subActions"])
        ids.extend(t["id"] for t in a["triggers"])
    if len(ids) != len(set(ids)):
        raise SystemExit("Duplicate deterministic IDs")
    if document != build():
        raise SystemExit("Non-deterministic document construction")


def main() -> None:
    patched_before = PATCHED.read_bytes()
    if sha256(patched_before) != EXPECTED_PATCHED_SHA256:
        raise SystemExit("install.patched.sb changed unexpectedly; refusing to build")
    document = build()
    first = encode_sb(document)
    second = encode_sb(build())
    if first != second:
        raise SystemExit("TipBot .sb build is not byte-deterministic")
    validate(document, first)
    OUTPUT.write_bytes(first)
    if PATCHED.read_bytes() != patched_before:
        raise SystemExit("install.patched.sb was modified")
    digest = sha256(first)
    (STREAMERBOT / "tipbot.sb.sha256").write_bytes((digest + "  tipbot.sb\n").encode("ascii"))
    print("TipBot import:", OUTPUT.relative_to(ROOT))
    print("TipBot import SHA256:", digest)
    print("SBAE/base64/gzip/JSON semantic round-trip: OK")
    print("Deterministic IDs/build, zero commands/triggers, blocking queue, embedded C#: OK")
    print("Central reflection-only native/SQLite/TipBot load order and framework-only references: OK")
    print("Ten minimal wrappers dispatch once, then return true; no assembly loading/references: OK")
    print("One generic type-10 bot/no-fallback response with null/empty Break guard: OK")
    print("install.patched.sb preserved:", EXPECTED_PATCHED_SHA256)
    print("Native trigger/timer bindings intentionally left for documented host UI steps.")


if __name__ == "__main__":
    main()
