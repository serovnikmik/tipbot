#!/usr/bin/env python3
"""Exercise update_tipbot.ps1 only against disposable copies of the live profile."""
from __future__ import annotations

import codecs
import copy
import csv
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

sys.dont_write_bytecode = True
ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))
import patch_live_central_reflection as contract  # noqa: E402

LIVE_ACTIONS = Path(r"C:\Streamer.bot\data\actions.json")
HOST_LOCK = Path(r"C:\Streamer.bot\Streamer.bot.exe.lock")
POWERSHELL = shutil.which("powershell.exe") or shutil.which("powershell")
OLD_CODE = "b2xkIGRpc3Bvc2FibGUgdXBkYXRlciBmaXh0dXJlIHNvdXJjZQ=="


def write_json(path: Path, value: dict) -> None:
    path.write_bytes(codecs.BOM_UTF8 + json.dumps(
        value, ensure_ascii=False, separators=(",", ":")).encode("utf-8"))


def host_running() -> bool:
    result = subprocess.run(
        ["tasklist", "/FI", "IMAGENAME eq Streamer.bot.exe", "/FO", "CSV", "/NH"],
        capture_output=True, text=True, encoding="utf-8", errors="replace", check=False,
        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0), timeout=30,
    )
    if result.returncode != 0:
        raise AssertionError("tasklist could not determine whether Streamer.bot is running")
    return any(row and row[0].strip().lower() == "streamer.bot.exe"
               for row in csv.reader(result.stdout.splitlines()))


def invoke(updater: Path, actions: Path, import_path: Path | None, backup: Path) -> subprocess.CompletedProcess:
    assert POWERSHELL, "Windows PowerShell 5.1 is required"
    command = [
        POWERSHELL, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(updater),
        "-ActionsPath", str(actions),
    ]
    if import_path is not None:
        command += ["-ImportPath", str(import_path)]
    command += ["-BackupRoot", str(backup), "-NoStart"]
    return subprocess.run(
        command, capture_output=True, text=True, encoding="utf-8", errors="replace",
        check=False, timeout=120, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
    )


def succeeded(result: subprocess.CompletedProcess) -> None:
    assert result.returncode == 0, f"updater failed\nstdout: {result.stdout}\nstderr: {result.stderr}"
    assert "http://" not in result.stdout.lower() and "https://" not in result.stdout.lower()
    assert "Backup: " in result.stdout


def refused(result: subprocess.CompletedProcess, text: str) -> None:
    assert result.returncode != 0, "unsafe updater invocation unexpectedly succeeded"
    assert text.lower() in result.stdout.lower(), (
        f"expected refusal {text!r}\nstdout: {result.stdout}\nstderr: {result.stderr}")


def deploy_count(package_tools: Path) -> int:
    marker = package_tools / "deploy-invocations.txt"
    if not marker.exists():
        return 0
    lines = marker.read_text(encoding="ascii").splitlines()
    assert all(line == "SkipBuild=True" for line in lines)
    return len(lines)


def main() -> None:
    assert POWERSHELL, "Windows PowerShell 5.1 is required"
    original_live_bytes = LIVE_ACTIONS.read_bytes()
    live = json.loads(original_live_bytes.decode("utf-8-sig"))
    import_path = ROOT / "streamerbot" / "tipbot.sb"
    imported = contract.decode_sb(import_path.read_bytes())
    imported_actions = imported["data"]["actions"]
    assert live["version"] == 24 and len(imported_actions) == 9

    fixture_document = copy.deepcopy(live)
    for action in fixture_document["actions"]:
        if action.get("id") == contract.CENTRAL[1]:
            block = next(s for s in action["subActions"] if s.get("type") == 99999)
            block["byteCode"] = OLD_CODE
            block["references"] = [contract.MSCORLIB]
        elif action.get("name") in contract.CURRENT_WRAPPERS:
            block = next(s for s in action["subActions"] if s.get("type") == 99999)
            block["byteCode"] = OLD_CODE
    original = copy.deepcopy(fixture_document)

    with tempfile.TemporaryDirectory(prefix="tipbot-updater-fixture-", dir=ROOT / "tools") as directory:
        root = Path(directory)
        host = root / "host"
        data = host / "data"
        tipbot = host / "TipBot"
        data.mkdir(parents=True)
        tipbot.mkdir(parents=True)
        actions = data / "actions.json"
        write_json(actions, fixture_document)
        (data / "preserve.json").write_text('{"fixture":"preserve"}', encoding="utf-8")
        (tipbot / "preserve.txt").write_text("fixture runtime", encoding="ascii")
        original_bytes = actions.read_bytes()

        package_tools = root / "package" / "tools"
        package_tools.mkdir(parents=True)
        updater = package_tools / "update_tipbot.ps1"
        shutil.copy2(ROOT / "tools" / "update_tipbot.ps1", updater)
        (package_tools / "deploy_tipbot.ps1").write_text(
            "param([switch]$SkipBuild)\n"
            "if (-not $SkipBuild) { throw 'SkipBuild was not supplied' }\n"
            "Add-Content -LiteralPath (Join-Path $PSScriptRoot 'deploy-invocations.txt') "
            "-Value 'SkipBuild=True' -Encoding Ascii\n",
            encoding="ascii",
        )

        first_backup = root / "backup-first"
        first = invoke(updater, actions, import_path, first_backup)
        succeeded(first)
        first_bytes = actions.read_bytes()
        assert first_bytes.startswith(codecs.BOM_UTF8)
        verified = json.loads(first_bytes.decode("utf-8-sig"))

        expected = copy.deepcopy(original)
        for action in expected["actions"]:
            if action.get("id") == contract.CENTRAL[1]:
                source = next(a for a in imported_actions if a["id"] == contract.CENTRAL[1])
                target_block = next(s for s in action["subActions"] if s.get("type") == 99999)
                source_block = next(s for s in source["subActions"] if s.get("type") == 99999)
                target_block["byteCode"] = source_block["byteCode"]
                target_block["references"] = copy.deepcopy(source_block["references"])
            elif action.get("name") in contract.CURRENT_WRAPPERS:
                source = next(a for a in imported_actions if a["name"] == action["name"])
                target_block = next(s for s in action["subActions"] if s.get("type") == 99999)
                source_block = next(s for s in source["subActions"] if s.get("type") == 99999)
                target_block["byteCode"] = source_block["byteCode"]
        assert verified == expected, "semantic diff contains a mutation outside approved fields"
        assert verified["queues"] == original["queues"]
        assert [a.get("triggers") for a in verified["actions"]] == [
            a.get("triggers") for a in original["actions"]]
        assert [a for a in verified["actions"] if "DonationAlerts" in a.get("name", "")] == [
            a for a in original["actions"] if "DonationAlerts" in a.get("name", "")]
        for key in original:
            if key not in ("actions", "queues"):
                assert verified[key] == original[key]
        assert (first_backup / "data" / "actions.json").read_bytes() == original_bytes
        assert (first_backup / "data" / "preserve.json").read_bytes() == (data / "preserve.json").read_bytes()
        assert (first_backup / "TipBot" / "preserve.txt").read_bytes() == (tipbot / "preserve.txt").read_bytes()
        assert deploy_count(package_tools) == 1

        default_import = root / "package" / "streamerbot" / "tipbot.sb"
        default_import.parent.mkdir()
        shutil.copy2(import_path, default_import)
        shutil.copy2(import_path.with_name(import_path.name + ".sha256"),
                     default_import.with_name(default_import.name + ".sha256"))
        second_backup = root / "backup-second"
        second = invoke(updater, actions, None, second_backup)
        succeeded(second)
        assert actions.read_bytes() == first_bytes, "second run was not byte-idempotent"
        assert (second_backup / "data" / "actions.json").read_bytes() == first_bytes
        assert (second_backup / "TipBot" / "preserve.txt").read_bytes() == (tipbot / "preserve.txt").read_bytes()
        assert deploy_count(package_tools) == 2

        bad_import = root / "bad-import" / "tipbot.sb"
        bad_import.parent.mkdir()
        shutil.copy2(import_path, bad_import)
        good_hash = hashlib.sha256(import_path.read_bytes()).hexdigest()
        bad_hash = ("0" if good_hash[0] != "0" else "1") + good_hash[1:]
        Path(str(bad_import) + ".sha256").write_text(
            bad_hash + "  tipbot.sb\n", encoding="ascii")
        checksum_backup = root / "backup-wrong-checksum"
        before_refusal = actions.read_bytes()
        refused(invoke(updater, actions, bad_import, checksum_backup), "checksum mismatch")
        assert actions.read_bytes() == before_refusal
        assert not checksum_backup.exists() and deploy_count(package_tools) == 2

        wrong_id = json.loads(actions.read_bytes().decode("utf-8-sig"))
        next(a for a in wrong_id["actions"] if a["name"] == "TipBot Admin Grant")["id"] = "wrong-fixture-id"
        write_json(actions, wrong_id)
        wrong_id_bytes = actions.read_bytes()
        id_backup = root / "backup-wrong-id"
        refused(invoke(updater, actions, import_path, id_backup), "wrong deterministic ID/name")
        assert actions.read_bytes() == wrong_id_bytes
        assert not id_backup.exists() and deploy_count(package_tools) == 2
        actions.write_bytes(first_bytes)

        if host_running():
            lock_result = "SKIP (Streamer.bot is running; live lock was not simulated)"
        elif HOST_LOCK.exists():
            lock_result = "SKIP (fixed host lock already exists)"
        else:
            assert not host_running(), "host state changed before lock simulation"
            created_lock = False
            try:
                with HOST_LOCK.open("xb"):
                    created_lock = True
                lock_backup = root / "backup-lock"
                before_lock = actions.read_bytes()
                refused(invoke(updater, actions, import_path, lock_backup), "host lock exists")
                assert actions.read_bytes() == before_lock
                assert not lock_backup.exists() and deploy_count(package_tools) == 2
                lock_result = "PASS (temporary fixed lock refused before backup/deploy)"
            finally:
                if created_lock:
                    HOST_LOCK.unlink()

    assert LIVE_ACTIONS.read_bytes() == original_live_bytes, "live actions.json changed during tests"
    action_count = len(verified["actions"])
    trigger_count = sum(len(a.get("triggers", [])) for a in verified["actions"])
    print("PowerShell one-click updater disposable live-profile fixture: PASS")
    print("Semantic diff: only central byteCode/references and eight wrapper byteCode fields changed")
    print(f"Preserved: {action_count} actions, {trigger_count} triggers, {len(verified['queues'])} queues, timers/root fields/all DonationAlerts actions")
    print("Second run idempotent; UTF-8 BOM; two byte-exact data+TipBot backups: PASS")
    print("Wrong checksum and wrong deterministic ID refused before backup/deploy: PASS")
    print("Lock-file refusal:", lock_result)
    print("All invocations used -NoStart; package deploy stub received -SkipBuild; live host was never started")


if __name__ == "__main__":
    main()
