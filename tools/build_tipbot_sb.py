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


TIP_COMMAND_NAMES = ("TipBot !tip", "TipBot !тип", "TipBot !t")
BALANCE_COMMAND_NAME = "TipBot !скокатипов"
ADMIN_GRANT_COMMAND_NAME = "TipBot !датьтипы"
BLOCK_TIPS_COMMAND_NAME = "TipBot !остудить"
UNBLOCK_TIPS_COMMAND_NAME = "TipBot !помиловать"
MODERATION_COMMAND_NAMES = (ADMIN_GRANT_COMMAND_NAME, BLOCK_TIPS_COMMAND_NAME, UNBLOCK_TIPS_COMMAND_NAME)
ADMIN_GRANT_GROUPS = ["Broadcaster", "Moderator"]


def command_trigger(action_name: str, command_id: str, index: int) -> dict:
    # Retain the original !tip and balance trigger IDs. Only the two newly split
    # aliases need new deterministic trigger IDs.
    trigger_key = action_name if index == 0 else action_name + ":" + command_id
    return {
        "commandId": command_id,
        "id": fixed_id("trigger", trigger_key),
        "type": 401,
        "enabled": True,
        "exclusions": [],
    }


def action(name: str, source_name: str, queue_id: str, central: bool = False,
           command_ids: list[str] | None = None) -> dict:
    action_id = fixed_id("action", name)
    triggers = []
    if command_ids:
        triggers = [command_trigger(name, command_id, index)
                    for index, command_id in enumerate(command_ids)]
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
        "triggers": triggers,
        "subActions": [code_block(name, source_name, central)] + (
            [native_response_guard(name), native_chat_response(name)]
            if name in RESPONSE_ACTIONS else []
        ),
    }


def command(name: str, alias: str, location: int = 1,
            permitted_groups: list[str] | None = None) -> dict:
    return {
        "id": fixed_id("command", name),
        "name": name,
        "enabled": True,
        "include": True,
        "mode": 0,
        "command": alias,
        "regexExplicitCapture": False,
        "location": location,
        "ignoreBotAccount": True,
        "ignoreInternal": True,
        "sources": 1,
        "persistCounter": False,
        "persistUserCounter": False,
        "caseSensitive": False,
        "globalCooldown": 0,
        "userCooldown": 0,
        "group": "TipBot",
        "grantType": 0,
        "permittedUsers": [],
        "permittedGroups": [] if permitted_groups is None else permitted_groups,
    }


def build() -> dict:
    queue_id = fixed_id("queue", QUEUE_NAME)
    tip_commands = [command(name, name.removeprefix("TipBot ")) for name in TIP_COMMAND_NAMES]
    balance_command = command(BALANCE_COMMAND_NAME, "!скокатипов")
    admin_grant_command = command(ADMIN_GRANT_COMMAND_NAME, "!датьтипы", location=0,
                                  permitted_groups=ADMIN_GRANT_GROUPS)
    block_tips_command = command(BLOCK_TIPS_COMMAND_NAME, "!остудить", location=0,
                                 permitted_groups=ADMIN_GRANT_GROUPS)
    unblock_tips_command = command(UNBLOCK_TIPS_COMMAND_NAME, "!помиловать", location=0,
                                   permitted_groups=ADMIN_GRANT_GROUPS)
    moderation_commands = [admin_grant_command, block_tips_command, unblock_tips_command]
    commands_by_name = {c["name"]: c for c in tip_commands + [balance_command] + moderation_commands}
    definitions = [
        ("TipBot Code", "TipBotAdapter.cs", True, None),
        ("TipBot Chat Message", "ChatMessageAction.cs", False, None),
        ("TipBot Tip Command", "TipCommandAction.cs", False,
         [commands_by_name[name]["id"] for name in TIP_COMMAND_NAMES]),
        ("TipBot Balance Command", "BalanceCommandAction.cs", False, [balance_command["id"]]),
        ("TipBot Admin Grant", "AdminGrantAction.cs", False, [admin_grant_command["id"]]),
        ("TipBot Block Tips", "BlockTipsAction.cs", False, [block_tips_command["id"]]),
        ("TipBot Unblock Tips", "UnblockTipsAction.cs", False, [unblock_tips_command["id"]]),
        ("TipBot Donation", "DonationAction.cs", False, None),
        ("TipBot Outbox Retry", "OutboxRetryAction.cs", False, None),
        ("TipBot Startup", "StartupAction.cs", False, None),
        ("TipBot Online Backup", "BackupAction.cs", False, None),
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
            "actions": [action(n, s, queue_id, c, cmd) for n, s, c, cmd in definitions],
            "queues": [{"id": queue_id, "blocking": True, "name": QUEUE_NAME}],
            "commands": tip_commands + [balance_command] + moderation_commands,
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
    if len(data["actions"]) != 11 or len(data["commands"]) != 7:
        raise SystemExit("Unexpected action/command count; expected eleven actions and seven single-alias commands")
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
        for trigger in a["triggers"]:
            if trigger["type"] != 401:
                raise SystemExit("Only known native command triggers are allowed in this import")
    if by_name["TipBot Chat Message"]["triggers"] or by_name["TipBot Donation"]["triggers"]:
        raise SystemExit("Generic chat/donation triggers are deliberate host-only bindings")

    command_by_id = {c["id"]: c for c in data["commands"]}
    if len(command_by_id) != 7:
        raise SystemExit("Duplicate command IDs")
    expected_bindings = [
        ("TipBot Tip Command", list(TIP_COMMAND_NAMES)),
        ("TipBot Balance Command", [BALANCE_COMMAND_NAME]),
        ("TipBot Admin Grant", [ADMIN_GRANT_COMMAND_NAME]),
        ("TipBot Block Tips", [BLOCK_TIPS_COMMAND_NAME]),
        ("TipBot Unblock Tips", [UNBLOCK_TIPS_COMMAND_NAME]),
    ]
    for action_name, command_names in expected_bindings:
        triggers = by_name[action_name]["triggers"]
        if len(triggers) != len(command_names):
            raise SystemExit("Missing native command binding: " + action_name)
        for index, (trigger, command_name) in enumerate(zip(triggers, command_names)):
            cmd = command_by_id.get(trigger["commandId"])
            expected_alias = command_name.removeprefix("TipBot ")
            if not cmd or cmd["name"] != command_name or cmd["command"] != expected_alias:
                raise SystemExit("Incorrect single-alias command/reference: " + command_name)
            if trigger != command_trigger(action_name, cmd["id"], index):
                raise SystemExit("Incorrect deterministic type-401 trigger: " + command_name)
            if (cmd["sources"] != 1 or not cmd["enabled"] or not cmd["ignoreInternal"]
                    or not cmd["ignoreBotAccount"]):
                raise SystemExit("Commands must be enabled, Twitch-only, and ignore bot/internal messages")
            expected_location = 0 if command_name in MODERATION_COMMAND_NAMES else 1
            if cmd["location"] != expected_location or cmd["mode"] != 0:
                raise SystemExit("Tip aliases must be Basic/Exact; moderation commands must be Basic/Start for arguments")
            if command_name in MODERATION_COMMAND_NAMES and (
                    cmd["grantType"] != 0 or cmd["permittedUsers"]
                    or cmd["permittedGroups"] != ADMIN_GRANT_GROUPS):
                raise SystemExit("Moderation commands must allow only Broadcaster/Moderator native groups")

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
    print("Deterministic IDs/build, commands/references, blocking queue, embedded C#: OK")
    print("Central reflection-only native/SQLite/TipBot load order and framework-only references: OK")
    print("Ten minimal wrappers dispatch once, then return true; no assembly loading/references: OK")
    print("Exactly five native type-10 bot/no-fallback responses with null/empty Break guards: OK")
    print("install.patched.sb preserved:", EXPECTED_PATCHED_SHA256)
    print("Native trigger/timer bindings intentionally left for documented host UI steps.")


if __name__ == "__main__":
    main()
