#!/usr/bin/env python3
"""Build and validate the separate two-call DonationAlerts rendering diagnostic."""
from __future__ import annotations

import base64
import uuid
from pathlib import Path

from build_patched_sb import decode_sb, encode_sb, normalized, sha256

ROOT = Path(__file__).resolve().parent.parent
STREAMERBOT = ROOT / "streamerbot"
SOURCE = STREAMERBOT / "DaRenderingDiagnosticAction.cs"
OUTPUT = STREAMERBOT / "diagnostics_da.sb"
CHECKSUM = STREAMERBOT / "diagnostics_da.sb.sha256"
NAMESPACE = uuid.UUID("0ca4a7f4-62b9-4f39-a064-7ef8e1f92570")
MSCORLIB = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\mscorlib.dll"
ACTION_NAME = "TipBot DA Rendering Diagnostic"
COMMAND_NAME = "TipBot !tipbotdadiag"
ALIAS = "!tipbotdadiag"
IMAGE_URL = ""


def fixed_id(kind: str, name: str) -> str:
    return str(uuid.uuid5(NAMESPACE, kind + ":" + name))


def code_block() -> dict:
    source = SOURCE.read_text(encoding="utf-8-sig")
    return {
        "name": "",
        "description": "Two static DA custom alerts: is_shown=0, wait 12 s, is_shown=1; no retries.",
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
            "name": "TipBot DonationAlerts rendering diagnostic",
            "author": "local",
            "version": "1.0.0",
            "description": "Manual Test Trigger or Broadcaster-only !tipbotdadiag. Two sends, 12 s apart; no autorun/retries.",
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
        raise SystemExit("diagnostics_da.sb semantic round-trip failed")
    if document["version"] != 24 or document["exportedFrom"] != "1.0.7":
        raise SystemExit("Unexpected DA diagnostic import schema/version")
    data = document["data"]
    if len(data["actions"]) != 1 or len(data["commands"]) != 1:
        raise SystemExit("DA diagnostic import must contain exactly one action and one command")
    if any(data[key] for key in ("queues", "timers", "websocketServers", "websocketClients")):
        raise SystemExit("DA diagnostic import must not add queues, timers, or sockets")
    if document["meta"]["autoRunAction"] is not None:
        raise SystemExit("DA diagnostic import must not autorun")

    act = data["actions"][0]
    cmd = data["commands"][0]
    if act != action() or cmd != command() or document != build():
        raise SystemExit("Non-deterministic DA diagnostic document")
    if act["queue"] is not None or not act["enabled"] or act["concurrent"]:
        raise SystemExit("DA diagnostic must use the default nonblocking action queue")
    if len(act["subActions"]) != 1 or act["subActions"][0]["type"] != 99999:
        raise SystemExit("DA diagnostic action must contain only one C# subAction")
    if act["subActions"][0]["precompile"] or act["subActions"][0]["references"] != [MSCORLIB]:
        raise SystemExit("DA diagnostic C# must be non-precompiled with mscorlib only")
    if act["triggers"] != [{
        "commandId": cmd["id"], "id": fixed_id("trigger", ACTION_NAME),
        "type": 401, "enabled": True, "exclusions": [],
    }]:
        raise SystemExit("DA diagnostic action must have exactly its deterministic command binding")
    expected_command = {
        "enabled": True, "command": ALIAS, "mode": 0, "location": 1,
        "ignoreBotAccount": True, "ignoreInternal": True, "sources": 1,
        "grantType": 0, "permittedUsers": [], "permittedGroups": ["Broadcaster"],
    }
    if any(cmd.get(key) != value for key, value in expected_command.items()):
        raise SystemExit("DA diagnostic command must be Basic/Exact Twitch-only Allow Broadcaster only")

    embedded = base64.b64decode(act["subActions"][0]["byteCode"], validate=True).decode("utf-8-sig")
    if normalized(embedded) != normalized(SOURCE.read_text(encoding="utf-8-sig")):
        raise SystemExit("Embedded DA diagnostic C# differs from source")
    required = [
        '"DA STATIC TEST ZERO"', '"DA STATIC TEST ONE"', '"0");', '"1");',
        'Thread.Sleep(12000);', 'Guid.NewGuid().ToString("N")',
        'CPH.SetArgument("daAlertImageUrl", ImageUrl)',
        'CPH.SetArgument("daAlertSoundUrl", "")',
        'CPH.SetArgument("daAlertIsShown", isShown)',
        'CPH.ExecuteMethod(Methods, "SendCustomAlert")',
        'CPH.LogInfo(LogPrefix + " ZERO result=" + zero)',
        'CPH.LogInfo(LogPrefix + " ONE result=" + one)',
        IMAGE_URL,
    ]
    if any(text not in embedded for text in required):
        raise SystemExit("DA diagnostic two-call/static/12-second/source contract differs")
    if embedded.count("CPH.ExecuteMethod(") != 1 or embedded.count("bool zero = Send(") != 1 \
            or embedded.count("bool one = Send(") != 1 or "for (" in embedded or "while (" in embedded:
        raise SystemExit("DA diagnostic must have two calls and no retry loop")
    forbidden = ["daAccessToken", "daRefreshToken", "Authorization", "CPH.SendMessage", "Service."]
    if any(text in embedded for text in forbidden):
        raise SystemExit("DA diagnostic contains forbidden token/header/direct-service access")
    ids = [act["id"], cmd["id"], act["triggers"][0]["id"], act["subActions"][0]["id"]]
    if len(ids) != len(set(ids)):
        raise SystemExit("Duplicate deterministic DA diagnostic IDs")


def main() -> None:
    document = build()
    first = encode_sb(document)
    second = encode_sb(build())
    if first != second:
        raise SystemExit("diagnostics_da.sb build is not byte-deterministic")
    validate(document, first)
    OUTPUT.write_bytes(first)
    digest = sha256(first)
    CHECKSUM.write_bytes((digest + "  diagnostics_da.sb\n").encode("ascii"))
    print("DA diagnostic import:", OUTPUT.relative_to(ROOT))
    print("DA diagnostic import SHA256:", digest)
    print("One action/command/trigger; default queue; Broadcaster-only; no timer/socket/autorun: OK")
    print("Two static sends 12 seconds apart, unique IDs/image/empty sound, no retries: OK")
    print("Deterministic IDs/build, semantic round-trip and embedded source: OK")


if __name__ == "__main__":
    main()
