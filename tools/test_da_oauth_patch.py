#!/usr/bin/env python3
"""Exercise patch_live_da_oauth only against a disposable project-local fixture."""
from __future__ import annotations

import base64
import codecs
import contextlib
import copy
import io
import json
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))
import patch_live_da_oauth as patcher  # noqa: E402


def main() -> None:
    imported = patcher.decode_sb(patcher.IMPORT.read_bytes())
    source_action = patcher.imported_action(imported)
    source_block = patcher.single_code_block(source_action, "fixture source")
    live = {
        "version": 24,
        "t": "disposable-fixture-timestamp",
        "actions": copy.deepcopy(imported["data"]["actions"]),
        "queues": copy.deepcopy(imported["data"]["queues"]),
        "commands": [{"id": "fixture-command", "name": "!da_connect"}],
        "timers": [{"id": "fixture-timer", "interval": 30}],
    }
    target = patcher.matching_action(live["actions"], source_action, "fixture")
    target_block = patcher.single_code_block(target, "fixture target")
    target_block["byteCode"] = base64.b64encode(b"old fixture source").decode("ascii")
    target_block["precompile"] = False
    target_block["references"] = ["fixture-existing-reference.dll"]
    live["actions"].append({
        "id": "fixture-tipbot-action-id",
        "name": "TipBot Code",
        "queue": "fixture-tipbot-queue",
        "triggers": [{"id": "fixture-tipbot-trigger", "type": 999}],
        "subActions": [{
            "id": "fixture-tipbot-code-id", "type": 99999, "name": "TipBot Method Collection",
            "byteCode": base64.b64encode(b"fixture TipBot bytes").decode("ascii"),
            "precompile": True, "references": ["fixture-tipbot-reference.dll"],
        }],
    })
    original = copy.deepcopy(live)

    with tempfile.TemporaryDirectory(prefix="da-oauth-fixture-", dir=ROOT / "tools") as directory:
        root = Path(directory)
        actions = root / "actions.json"
        commands = root / "commands.json"
        actions.write_bytes(codecs.BOM_UTF8 + json.dumps(
            live, ensure_ascii=False, separators=(",", ":")
        ).encode("utf-8"))
        original_bytes = actions.read_bytes()
        commands.write_bytes(b'{"version":7,"commands":[{"id":"fixture-command"}]}')
        commands_before = commands.read_bytes()

        # Never call the live guard or live path in this fixture test.
        patcher.ACTIONS = actions
        patcher.HOST_LOCK = root / "closed-host.lock"
        closed_checks = []
        patcher.ensure_host_closed = lambda: closed_checks.append(True)
        with contextlib.redirect_stdout(io.StringIO()):
            patcher.main()

        expected = copy.deepcopy(original)
        expected_target = patcher.matching_action(expected["actions"], source_action, "expected fixture")
        expected_block = patcher.single_code_block(expected_target, "expected fixture")
        expected_block["byteCode"] = source_block["byteCode"]
        verified_bytes = actions.read_bytes()
        verified = json.loads(verified_bytes.decode("utf-8-sig"))
        assert verified_bytes.startswith(codecs.BOM_UTF8)
        assert verified == expected, "mutation outside central DonationAlerts byteCode"
        assert expected_block["precompile"] is False
        assert expected_block["references"] == ["fixture-existing-reference.dll"]
        assert commands.read_bytes() == commands_before
        backups = list(root.glob("actions.json.pre-da-oauth-*.bak"))
        assert len(backups) == 1 and backups[0].read_bytes() == original_bytes
        assert len(closed_checks) == 2
        assert verified["actions"][-1] == original["actions"][-1], "TipBot fixture changed"
        assert verified["commands"] == original["commands"] and verified["timers"] == original["timers"]

        # Already-current code is accepted without changing any other bytes/fields.
        with contextlib.redirect_stdout(io.StringIO()):
            patcher.main()
        assert json.loads(actions.read_bytes().decode("utf-8-sig")) == expected
        assert len(list(root.glob("actions.json.pre-da-oauth-*.bak"))) == 2
        assert len(closed_checks) == 4
        assert commands.read_bytes() == commands_before

    print("Disposable DonationAlerts live-patch fixture: PASS")
    print("Only central byteCode changed; precompile/references/IDs/triggers/queues/TipBot/commands/timers preserved.")
    print("Timestamped byte-exact backup, two closed-host checks, atomic BOM write and post-write comparison: OK")


if __name__ == "__main__":
    main()
