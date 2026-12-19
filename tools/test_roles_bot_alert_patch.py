#!/usr/bin/env python3
"""Exercise patch_live_roles_bot_alert.py only against a disposable fixture."""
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
import patch_live_roles_bot_alert as patcher  # noqa: E402


def old_source() -> str:
    return base64.b64encode(b"old disposable roles/bot/alert fixture source").decode("ascii")


def pin_legacy_import() -> None:
    patcher.central_patch.IMPORT = ROOT / "tools" / "fixtures" / "v2.0.7" / "tipbot.sb"
    patcher.central_patch.IMPORT_SHA256 = ROOT / "tools" / "fixtures" / "v2.0.7" / "tipbot.sb.sha256"


def refuse_current_import() -> None:
    patcher.central_patch.IMPORT = ROOT / "streamerbot" / "tipbot.sb"
    patcher.central_patch.IMPORT_SHA256 = ROOT / "streamerbot" / "tipbot.sb.sha256"
    try:
        patcher.load_new_actions()
    except SystemExit as exc:
        assert "legacy v2.0.7 tipbot.sb must contain exactly 9 deterministic actions and 5 commands" in str(exc)
    else:
        raise AssertionError("historical roles/bot/alert patch did not refuse the current v2.0.8 import")
    finally:
        pin_legacy_import()


def main() -> None:
    pin_legacy_import()
    refuse_current_import()
    tipbot = patcher.central_patch.decode_sb(patcher.central_patch.IMPORT.read_bytes())
    patched_da = patcher.da_patch.decode_sb(patcher.da_patch.IMPORT.read_bytes())
    imported_da = patcher.da_patch.imported_action(patched_da)
    assert len(tipbot["data"]["actions"]) == 9 and len(tipbot["data"]["commands"]) == 5
    actions = copy.deepcopy(tipbot["data"]["actions"])
    actions.append(copy.deepcopy(imported_da))
    actions.append({
        "id": "fixture-unrelated-action", "name": "Fixture Unrelated", "queue": "fixture-other-queue",
        "enabled": True, "triggers": [{"id": "fixture-unrelated-trigger", "type": 777}],
        "subActions": [{"id": "fixture-unrelated-code", "type": 99999, "byteCode": old_source()}],
        "custom": {"preserve": True},
    })
    for action in actions:
        if action["name"] in patcher.central_patch.REQUIRED_HOST_TRIGGERS:
            action["triggers"] = [{
                "id": "fixture-host-" + action["name"], "type": 999,
                "enabled": True, "payload": {"preserve": True},
            }]
        if action["name"] in ("TipBot Outbox Retry", "TipBot Online Backup"):
            action["triggers"] = [{"id": "fixture-timer-" + action["name"], "type": 888, "enabled": True}]
        if action["name"] == "TipBot Code" or action["name"] in patcher.central_patch.WRAPPERS \
                or action["name"] == patcher.ADMIN_NAME:
            action["subActions"][0]["byteCode"] = old_source()
        if action["name"] == patcher.da_patch.ACTION_NAME:
            patcher.da_patch.single_code_block(action, "fixture DA")["byteCode"] = old_source()
    document = {
        "version": 24,
        "actions": actions,
        "queues": copy.deepcopy(tipbot["data"]["queues"])
                  + copy.deepcopy(patched_da["data"]["queues"])
                  + [{"id": "fixture-other-queue", "blocking": False}],
        "timers": [{"id": "fixture-root-timer", "interval": 30}],
        "commands": copy.deepcopy(tipbot["data"]["commands"]) + copy.deepcopy(patched_da["data"]["commands"]),
        "fixtureRootSetting": {"preserve": ["all", "values"]},
    }
    original = copy.deepcopy(document)

    with tempfile.TemporaryDirectory(prefix="roles-bot-alert-fixture-", dir=ROOT / "tools") as directory:
        root = Path(directory)
        actions_path = root / "actions.json"
        commands_path = root / "commands.json"
        actions_path.write_bytes(codecs.BOM_UTF8 + json.dumps(
            document, ensure_ascii=False, separators=(",", ":")).encode("utf-8"))
        commands_bytes = codecs.BOM_UTF8 + b'{"commands":[{"id":"must-not-change","permittedGroups":["Broadcaster","Moderator"]}]}'
        commands_path.write_bytes(commands_bytes)
        original_bytes = actions_path.read_bytes()
        patcher.ACTIONS = actions_path
        patcher.HOST_LOCK = root / "closed-host.lock"

        patcher.HOST_LOCK.touch()
        try:
            with contextlib.redirect_stdout(io.StringIO()):
                patcher.main()
        except SystemExit as exc:
            assert "host lock exists" in str(exc)
        else:
            raise AssertionError("open/locked host fixture was not refused")
        assert actions_path.read_bytes() == original_bytes
        assert commands_path.read_bytes() == commands_bytes
        assert not list(root.glob("*.bak"))
        patcher.HOST_LOCK.unlink()

        closed_checks = []
        patcher.ensure_host_closed = lambda: closed_checks.append(True)
        with contextlib.redirect_stdout(io.StringIO()):
            patcher.main()
        verified = json.loads(actions_path.read_bytes().decode("utf-8-sig"))
        assert actions_path.read_bytes().startswith(codecs.BOM_UTF8)
        assert commands_path.read_bytes() == commands_bytes

        expected = copy.deepcopy(original)
        for action in expected["actions"]:
            if action["name"] == "TipBot Code":
                source = next(a for a in tipbot["data"]["actions"] if a["name"] == action["name"])
                action["subActions"][0]["byteCode"] = source["subActions"][0]["byteCode"]
                action["subActions"][0]["references"] = copy.deepcopy(source["subActions"][0]["references"])
            elif action["name"] in patcher.central_patch.WRAPPERS or action["name"] == patcher.ADMIN_NAME:
                source = next(a for a in tipbot["data"]["actions"] if a["name"] == action["name"])
                action["subActions"][0]["byteCode"] = source["subActions"][0]["byteCode"]
            elif action["name"] == patcher.da_patch.ACTION_NAME:
                patcher.da_patch.single_code_block(action, "expected DA")["byteCode"] = copy.deepcopy(
                    patcher.da_patch.single_code_block(imported_da, "import DA")["byteCode"])
        assert verified == expected, "mutation outside the approved code fields"
        assert len(closed_checks) == 2
        backups = list(root.glob("actions.json.pre-tipbot-roles-bot-alert-*.bak"))
        assert len(backups) == 1 and backups[0].read_bytes() == original_bytes

        second_bytes = actions_path.read_bytes()
        with contextlib.redirect_stdout(io.StringIO()):
            patcher.main()
        assert json.loads(actions_path.read_bytes().decode("utf-8-sig")) == expected
        assert commands_path.read_bytes() == commands_bytes
        assert len(closed_checks) == 4
        backups = sorted(root.glob("actions.json.pre-tipbot-roles-bot-alert-*.bak"))
        assert len(backups) == 2 and backups[-1].read_bytes() == second_bytes

        mismatch = json.loads(actions_path.read_bytes().decode("utf-8-sig"))
        next(a for a in mismatch["actions"] if a["name"] == patcher.ADMIN_NAME)["id"] = "wrong-fixture-id"
        actions_path.write_bytes(codecs.BOM_UTF8 + json.dumps(mismatch, ensure_ascii=False).encode("utf-8"))
        before_refusal = actions_path.read_bytes()
        try:
            with contextlib.redirect_stdout(io.StringIO()):
                patcher.main()
        except SystemExit as exc:
            assert "wrong deterministic ID/name" in str(exc)
        else:
            raise AssertionError("wrong deterministic ID was not refused")
        assert actions_path.read_bytes() == before_refusal
        assert commands_path.read_bytes() == commands_bytes
        assert len(list(root.glob("actions.json.pre-tipbot-roles-bot-alert-*.bak"))) == 2

    print("Disposable pinned-v2.0.7 roles/bot/alert fixture: PASS; current v2.0.8 import refused")
    print("Closed/locked host refused before writes; two checks per successful run: OK")
    print("TipBot central + eight wrappers + DA central byteCode only; commands.json byte-identical: OK")
    print("All IDs, native permissions, triggers, timers, queues and unrelated fields preserved")
    print("Byte-exact backups, atomic BOM writes, full post-write comparison, idempotency and wrong-ID refusal: OK")


if __name__ == "__main__":
    main()
