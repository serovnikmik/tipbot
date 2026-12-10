#!/usr/bin/env python3
"""Apply prepared .sb imports to a closed Streamer.bot 1.0.7 profile."""
from __future__ import annotations

import copy
import datetime as dt
import json
import sys
from pathlib import Path

from build_patched_sb import decode_sb

ROOT = Path(__file__).resolve().parent.parent
DATA = Path(r"C:\TipStreamers.bot\app\data")
ACTIONS = DATA / "actions.json"
COMMANDS = DATA / "commands.json"
IMPORTS = [ROOT / "streamerbot" / "install.patched.sb", ROOT / "streamerbot" / "tipbot.sb"]


def load_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def main() -> None:
    if any(p.exists() for p in [Path(r"C:\TipStreamers.bot\app\Streamer.bot.exe.lock")]):
        raise SystemExit("Unexpected host lock file; refusing offline import")
    actions_doc = load_json(ACTIONS)
    commands_doc = load_json(COMMANDS)
    if actions_doc.get("version") != 24 or commands_doc.get("version") != 7:
        raise SystemExit("Unexpected Streamer.bot data schema version")

    before_actions = len(actions_doc["actions"])
    before_queues = len(actions_doc["queues"])
    before_commands = len(commands_doc["commands"])
    action_ids = {a["id"] for a in actions_doc["actions"]}
    queue_ids = {q["id"] for q in actions_doc["queues"]}
    command_ids = {c["id"] for c in commands_doc["commands"]}

    for import_path in IMPORTS:
        document = decode_sb(import_path.read_bytes())
        payload = document["data"]
        for queue in payload["queues"]:
            if queue["id"] in queue_ids:
                raise SystemExit("Queue ID collision: " + queue["id"])
            actions_doc["queues"].append(copy.deepcopy(queue))
            queue_ids.add(queue["id"])
        for action in payload["actions"]:
            if action["id"] in action_ids:
                raise SystemExit("Action ID collision: " + action["id"])
            if action.get("queue") is not None and action["queue"] not in queue_ids:
                raise SystemExit("Missing action queue: " + action["name"])
            for trigger in action.get("triggers", []):
                if "commandId" in trigger and trigger["commandId"] not in command_ids | {
                    c["id"] for c in payload["commands"]
                }:
                    raise SystemExit("Missing command binding: " + action["name"])
            actions_doc["actions"].append(copy.deepcopy(action))
            action_ids.add(action["id"])
        for command in payload["commands"]:
            if command["id"] in command_ids:
                raise SystemExit("Command ID collision: " + command["id"])
            commands_doc["commands"].append(copy.deepcopy(command))
            command_ids.add(command["id"])

    for command in commands_doc["commands"]:
        if command["name"] in ("!da_connect", "!da_start"):
            command["enabled"] = True
            command["permittedUsers"] = []
            command["permittedGroups"] = ["Broadcaster"]

    if len(actions_doc["actions"]) != before_actions + 12:
        raise SystemExit("Unexpected action count")
    if len(actions_doc["queues"]) != before_queues + 2:
        raise SystemExit("Unexpected queue count")
    if len(commands_doc["commands"]) != before_commands + 4:
        raise SystemExit("Unexpected command count")

    now = dt.datetime.now().astimezone().isoformat()
    actions_doc["t"] = now
    commands_doc["t"] = now
    ACTIONS.write_text(json.dumps(actions_doc, ensure_ascii=False, separators=(",", ":")), encoding="utf-8-sig")
    COMMANDS.write_text(json.dumps(commands_doc, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")

    # Re-read everything to prove that the live files contain the expected deterministic imports.
    check_actions = load_json(ACTIONS)
    check_commands = load_json(COMMANDS)
    names = {a["name"] for a in check_actions["actions"]}
    required = {"-- DonationAlerts Code", "TipBot Code", "TipBot Tip Command", "TipBot Donation"}
    if not required.issubset(names):
        raise SystemExit("Post-write action verification failed")
    for command in check_commands["commands"]:
        if command["name"] in ("!da_connect", "!da_start"):
            assert command["enabled"] and command["permittedGroups"] == ["Broadcaster"]
            assert command["permittedUsers"] == []
    print("Offline import applied: 12 actions, 2 queues, 4 commands added.")
    print("DonationAlerts OAuth commands enabled for Broadcaster only.")


if __name__ == "__main__":
    main()
