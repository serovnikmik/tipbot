#!/usr/bin/env python3
"""Build and validate the separate one-action direct Helix diagnostic import."""
from __future__ import annotations

import base64
import uuid
from pathlib import Path

from build_patched_sb import decode_sb, encode_sb, normalized, sha256

ROOT = Path(__file__).resolve().parent.parent
STREAMERBOT = ROOT / "streamerbot"
SOURCE = STREAMERBOT / "DirectHelixDiagnosticAction.cs"
OUTPUT = STREAMERBOT / "diagnostics.sb"
CHECKSUM = STREAMERBOT / "diagnostics.sb.sha256"
NAMESPACE = uuid.UUID("ceea0355-28a1-4e02-a7af-e7df77158a4b")
MSCORLIB = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\mscorlib.dll"
ACTION_NAME = "TipBot Direct Helix Diagnostic"
COMMAND_NAME = "TipBot !tipbotdiag"
ALIAS = "!tipbotdiag"


def fixed_id(kind: str, name: str) -> str:
    return str(uuid.uuid5(NAMESPACE, kind + ":" + name))


def code_block() -> dict:
    source = SOURCE.read_text(encoding="utf-8-sig")
    return {
        "name": "",
        "description": "One manual bot Helix send; result fields only; no token/header access.",
        "references": [MSCORLIB],
        "precompile": False,
        "delayStart": False,
        "saveResultToVariable": False,
        "saveToVariable": "",
        "byteCode": base64.b64encode((normalized(source) + "\r\n").encode("utf-8")).decode("ascii"),
        "id": fixed_id("code", ACTION_NAME),
        "weight": 0.0,
        "type": 99999,
        "parentId": None,
        "enabled": True,
        "index": 0,
    }


def command() -> dict:
    return {
        "id": fixed_id("command", COMMAND_NAME),
        "name": COMMAND_NAME,
        "enabled": True,
        "include": True,
        "mode": 0,
        "command": ALIAS,
        "regexExplicitCapture": False,
        "location": 1,
        "ignoreBotAccount": True,
        "ignoreInternal": True,
        "sources": 1,
        "persistCounter": False,
        "persistUserCounter": False,
        "caseSensitive": False,
        "globalCooldown": 0,
        "userCooldown": 0,
        "group": "TipBot Diagnostics",
        "grantType": 0,
        "permittedUsers": [],
        "permittedGroups": ["Broadcaster"],
    }


def action() -> dict:
    cmd = command()
    return {
        "id": fixed_id("action", ACTION_NAME),
        "queue": None,
        "enabled": True,
        "excludeFromHistory": False,
        "excludeFromPending": False,
        "name": ACTION_NAME,
        "group": "TipBot Diagnostics",
        "alwaysRun": False,
        "randomAction": False,
        "concurrent": False,
        "collapsedGroups": [],
        "triggers": [{
            "commandId": cmd["id"],
            "id": fixed_id("trigger", ACTION_NAME),
            "type": 401,
            "enabled": True,
            "exclusions": [],
        }],
        "subActions": [code_block()],
    }


def build() -> dict:
    return {
        "meta": {
            "name": "TipBot direct Helix diagnostic",
            "author": "local",
            "version": "1.0.0",
            "description": "Manual Test Trigger or Broadcaster-only !tipbotdiag. Exactly one bot Helix send per execution; no autorun.",
            "autoRunAction": None,
            "minimumVersion": "1.0.7",
        },
        "version": 24,
        "exportedFrom": "1.0.7",
        "minimumVersion": "1.0.7",
        "data": {
            "actions": [action()],
            "queues": [],
            "commands": [command()],
            "websocketServers": [],
            "websocketClients": [],
            "timers": [],
        },
    }


def validate(document: dict, output_bytes: bytes) -> None:
    if decode_sb(encode_sb(document)) != document or decode_sb(output_bytes) != document:
        raise SystemExit("diagnostics.sb semantic round-trip failed")
    if document["version"] != 24 or document["exportedFrom"] != "1.0.7":
        raise SystemExit("Unexpected diagnostic import schema/version")
    data = document["data"]
    if len(data["actions"]) != 1 or len(data["commands"]) != 1:
        raise SystemExit("Diagnostic import must contain exactly one action and one command")
    if any(data[key] for key in ("queues", "timers", "websocketServers", "websocketClients")):
        raise SystemExit("Diagnostic import must not add queues, timers, or sockets")
    if document["meta"]["autoRunAction"] is not None:
        raise SystemExit("Diagnostic import must not autorun")

    act = data["actions"][0]
    cmd = data["commands"][0]
    if act != action() or cmd != command() or document != build():
        raise SystemExit("Non-deterministic diagnostic document")
    if act["queue"] is not None or not act["enabled"] or act["concurrent"]:
        raise SystemExit("Unexpected diagnostic action queue/enabled/concurrency fields")
    if len(act["subActions"]) != 1 or act["subActions"][0]["type"] != 99999:
        raise SystemExit("Diagnostic action must contain only one C# subAction")
    if act["subActions"][0]["precompile"] or act["subActions"][0]["references"] != [MSCORLIB]:
        raise SystemExit("Diagnostic C# must be non-precompiled with mscorlib only")
    if act["triggers"] != [{
        "commandId": cmd["id"], "id": fixed_id("trigger", ACTION_NAME),
        "type": 401, "enabled": True, "exclusions": [],
    }]:
        raise SystemExit("Diagnostic action must have exactly its deterministic enabled command binding")
    expected_command = {
        "enabled": True, "command": ALIAS, "mode": 0, "location": 1,
        "ignoreBotAccount": True, "ignoreInternal": True, "sources": 1,
        "grantType": 0, "permittedUsers": [], "permittedGroups": ["Broadcaster"],
    }
    if any(cmd.get(key) != value for key, value in expected_command.items()):
        raise SystemExit("Diagnostic command must be enabled Basic/Exact Twitch-only Allow Broadcaster only")

    embedded = base64.b64decode(act["subActions"][0]["byteCode"], validate=True).decode("utf-8-sig")
    if normalized(embedded) != normalized(SOURCE.read_text(encoding="utf-8-sig")):
        raise SystemExit("Embedded diagnostic C# differs from source")
    required = [
        'GetField("_twitchService", PrivateInstance)',
        'GetField("_9YM78frvqw6BFLzgJoiqC4AXHV2", PrivateInstance)',
        'GetMethod("_lJJDvucfEpQGTyw4E7qo8ZOFFnR", PublicInstance)',
        'CPH.TwitchGetBot()', 'CPH.TwitchGetBroadcaster()',
        '"TIPBOT DIRECT HELIX DIAG " + utc', 'broadcasterId, senderId, message, null, false',
        'await sendTask.ConfigureAwait(false)',
    ]
    if any(text not in embedded for text in required) or embedded.count("send.Invoke(") != 1:
        raise SystemExit("Diagnostic reflection/identity/single-send/await contract differs")
    forbidden = ["TwitchOAuthToken", "TwitchClientId", "CPH.SendMessage", "Authorization", "Client-Id"]
    if any(text in embedded for text in forbidden):
        raise SystemExit("Diagnostic source contains a forbidden token/header/native-send access")
    ids = [act["id"], cmd["id"], act["triggers"][0]["id"], act["subActions"][0]["id"]]
    if len(ids) != len(set(ids)):
        raise SystemExit("Duplicate deterministic diagnostic IDs")


def main() -> None:
    document = build()
    first = encode_sb(document)
    second = encode_sb(build())
    if first != second:
        raise SystemExit("diagnostics.sb build is not byte-deterministic")
    validate(document, first)
    OUTPUT.write_bytes(first)
    digest = sha256(first)
    CHECKSUM.write_bytes((digest + "  diagnostics.sb\n").encode("ascii"))
    print("Diagnostic import:", OUTPUT.relative_to(ROOT))
    print("Diagnostic import SHA256:", digest)
    print("One action/one C# block/one enabled Broadcaster-only command; no queue/timer/socket/autorun: OK")
    print("Deterministic IDs/build, semantic round-trip, embedded source and single-send safety contract: OK")


if __name__ == "__main__":
    main()
