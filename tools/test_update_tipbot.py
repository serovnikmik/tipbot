#!/usr/bin/env python3
"""Disposable v2 deploy/update/migration tests; never reads or writes a live host."""
from __future__ import annotations

import codecs
import copy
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
from build_patched_sb import encode_sb  # noqa: E402

POWERSHELL = shutil.which("powershell.exe") or shutil.which("powershell")
OLD_CODE = "b2xkIGRpc3Bvc2FibGUgdjIgZml4dHVyZSBzb3VyY2U="
HOST_TRIGGERS = {"TipBot Chat Message", "TipBot Donation", "TipBot Startup"}
NEW_TIP_BLOCK_ACTIONS = {"TipBot Block Tips", "TipBot Unblock Tips"}
NEW_TIP_BLOCK_COMMANDS = {"TipBot !остудить", "TipBot !помиловать"}
BIN_FILES = (
    "TipBot.dll", "System.Data.SQLite.dll", "e_sqlite3.dll",
    "System.Net.WebSockets.Client.dll", "System.Net.WebSockets.dll", "System.Runtime.Serialization.dll",
    "System.Runtime.Serialization.Formatters.dll", "System.Runtime.Serialization.Json.dll",
    "System.Runtime.Serialization.Primitives.dll", "System.Runtime.Serialization.Xml.dll",
)
PAYLOAD_FILES = (
    "overlay/index.html", "admin/index.html", "marker/index.html", "assets/tip-frame.png",
    "assets/tip-frame-empty.png", "assets/tip-button-inactive-112x50.png", "assets/rakiyana_avatar_icon.png",
    "assets/twitch-profile-icon.png", "assets/fonts/radiance-light.otf",
    "assets/Ui_coins.mp3",
)


def write_json(path: Path, value: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(codecs.BOM_UTF8 + json.dumps(
        value, ensure_ascii=False, separators=(",", ":")).encode("utf-8"))


def snapshot_tree(root: Path) -> dict[str, bytes]:
    return {
        str(path.relative_to(root)).replace("\\", "/"): path.read_bytes()
        for path in sorted(root.rglob("*")) if path.is_file()
    }


def invoke(updater: Path, install: Path, legacy: Path, *, migrate: bool = False,
           import_path: Path | None = None, backup: Path | None = None) -> subprocess.CompletedProcess:
    assert POWERSHELL, "Windows PowerShell 5.1 is required"
    command = [
        POWERSHELL, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(updater),
        "-InstallRoot", str(install), "-LegacyRoot", str(legacy), "-NoStart",
    ]
    if migrate:
        command.append("-Migrate")
    if import_path is not None:
        command += ["-ImportPath", str(import_path)]
    if backup is not None:
        command += ["-BackupRoot", str(backup)]
    return subprocess.run(
        command, capture_output=True, text=True, encoding="utf-8", errors="replace",
        check=False, timeout=180, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
    )


def succeeded(result: subprocess.CompletedProcess) -> None:
    assert result.returncode == 0, f"updater failed\nstdout: {result.stdout}\nstderr: {result.stderr}"
    assert "Backup: " in result.stdout


def refused(result: subprocess.CompletedProcess, text: str) -> None:
    assert result.returncode != 0, "unsafe updater invocation unexpectedly succeeded"
    assert text.lower() in result.stdout.lower(), (
        f"expected refusal {text!r}\nstdout: {result.stdout}\nstderr: {result.stderr}")


def make_package(root: Path, *, post_deploy_failure: bool = False) -> tuple[Path, Path]:
    package = root / "package"
    tools = package / "tools"
    tools.mkdir(parents=True)
    shutil.copy2(ROOT / "tools" / "update_tipbot.ps1", tools / "update_tipbot.ps1")
    deploy_source = (ROOT / "tools" / "deploy_tipbot.ps1").read_text(encoding="utf-8")
    process_check = "Get-Process -Name 'Streamer.bot' -ErrorAction SilentlyContinue"
    assert process_check in deploy_source, "deploy must retain its global closed-host guard"
    # The real host may be running; only the disposable package copy stubs that global probe.
    deploy_source = deploy_source.replace(process_check, "@()")
    if post_deploy_failure:
        deploy_source += """

# Disposable regression injection: deploy succeeds, then profile access fails.
$injectedCommands = Join-Path $InstallRoot 'app\\data\\commands.json'
Remove-Item -LiteralPath $injectedCommands -Force
New-Item -ItemType Directory -Path $injectedCommands | Out-Null
"""
    (tools / "deploy_tipbot.ps1").write_text(deploy_source, encoding="utf-8")
    import_source = ROOT / "streamerbot" / "tipbot.sb"
    import_path = package / "streamerbot" / "tipbot.sb"
    import_path.parent.mkdir(parents=True)
    shutil.copy2(import_source, import_path)
    shutil.copy2(import_source.with_name(import_source.name + ".sha256"),
                 import_path.with_name(import_path.name + ".sha256"))
    for name in BIN_FILES:
        path = package / "bin" / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(("v2 package " + name).encode("ascii"))
    for name in ("TipBotUpdater.exe", "TipBotUpdater.exe.config"):
        path = package / "updater" / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(("migration updater " + name).encode("ascii"))
    for name in PAYLOAD_FILES:
        path = package / Path(name)
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(("package default " + name).encode("utf-8"))
    write_json(package / "config" / "settings.json", {"package": "default"})
    write_json(package / "config" / "extension.local.example.json", {"enabled": False})
    return tools / "update_tipbot.ps1", import_path


def fixture_document(imported: dict) -> dict:
    document = {
        "version": 24,
        "actions": [copy.deepcopy(a) for a in imported["data"]["actions"]
                    if a["name"] not in NEW_TIP_BLOCK_ACTIONS],
        "queues": copy.deepcopy(imported["data"]["queues"]) + [
            {"id": "queue-preserved", "name": "Queue preserved"}],
        "timers": [{"id": "timer-preserved", "enabled": True}],
        "customRoot": {"keep": "yes"},
    }
    for action in document["actions"]:
        if action.get("id") == contract.CENTRAL[1]:
            block = next(s for s in action["subActions"] if s.get("type") == 99999)
            block["byteCode"] = OLD_CODE
            block["references"] = [contract.MSCORLIB]
        elif action.get("name") in contract.CURRENT_WRAPPERS:
            block = next(s for s in action["subActions"] if s.get("type") == 99999)
            block["byteCode"] = OLD_CODE
        if action.get("name") in HOST_TRIGGERS:
            action.setdefault("triggers", []).append(
                {"id": "fixture-host-" + action["name"], "enabled": True})
    document["actions"].append({
        "id": "custom-action-preserved", "name": "Custom action preserved",
        "subActions": [], "triggers": [{"id": "custom-trigger-preserved"}],
    })
    return document


def fixture_commands(imported: dict) -> dict:
    return {
        "version": 24,
        "commands": [copy.deepcopy(c) for c in imported["data"]["commands"]
                     if c["name"] not in NEW_TIP_BLOCK_COMMANDS] + [
            {"id": "custom-command-preserved", "name": "Custom command preserved",
             "command": "!custom", "enabled": True}],
        "customRoot": {"keep": "commands"},
    }


def patched_document(original: dict, original_commands: dict, imported: dict) -> tuple[dict, dict]:
    expected = copy.deepcopy(original)
    expected_commands = copy.deepcopy(original_commands)
    imported_actions = imported["data"]["actions"]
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
    for source in imported_actions:
        if source["name"] in NEW_TIP_BLOCK_ACTIONS:
            expected["actions"].append(copy.deepcopy(source))
    for source in imported["data"]["commands"]:
        if source["name"] in NEW_TIP_BLOCK_COMMANDS:
            expected_commands["commands"].append(copy.deepcopy(source))
    return expected, expected_commands


def make_legacy(root: Path, actions_document: dict, commands_document: dict) -> Path:
    legacy = root / "disposable-legacy" / "Streamer.bot"
    data = legacy / "data"
    tipbot = legacy / "TipBot"
    write_json(data / "actions.json", actions_document)
    write_json(data / "commands.json", commands_document)
    (data / "auth.db").write_bytes(b"disposable auth database")
    (data / "host-settings.json").write_bytes(b"whole host copy marker")
    (legacy / "Streamer.bot.exe").write_bytes(b"disposable host executable")
    (tipbot / "data").mkdir(parents=True)
    (tipbot / "data" / "tipbot.db").write_bytes(b"disposable non-sqlite fixture database")
    (tipbot / "data" / "avatars").mkdir()
    (tipbot / "data" / "avatars" / "custom.png").write_bytes(b"custom avatar cache")
    write_json(tipbot / "config" / "settings.json", {"custom": "preserve me"})
    write_json(tipbot / "config" / "extension.local.json", {"custom": "preserve extension"})
    (tipbot / "assets").mkdir()
    (tipbot / "assets" / "rakiyana_avatar_icon.png").write_bytes(b"custom broadcaster avatar")
    (tipbot / "assets" / "custom-asset.bin").write_bytes(b"custom asset survives deploy")
    (tipbot / "updater").mkdir()
    (tipbot / "updater" / "old.exe").write_bytes(b"obsolete nested updater")
    backups = tipbot / "backups"
    backups.mkdir()
    for index in range(12):
        path = backups / f"backup-{index:02d}.db"
        path.write_bytes(f"sqlite backup {index}".encode("ascii"))
        os.utime(path, (1_700_000_000 + index, 1_700_000_000 + index))
    return legacy


def read_actions(path: Path) -> dict:
    return json.loads(path.read_bytes().decode("utf-8-sig"))


def malformed_import(root: Path, imported: dict, mutation) -> Path:
    document = copy.deepcopy(imported)
    mutation(document)
    path = root / "tipbot.sb"
    path.parent.mkdir(parents=True)
    payload = encode_sb(document)
    path.write_bytes(payload)
    Path(str(path) + ".sha256").write_text(
        hashlib.sha256(payload).hexdigest() + "  tipbot.sb\n", encoding="ascii")
    return path


def imported_action(document: dict, name: str) -> dict:
    return next(a for a in document.get("data", document)["actions"] if a["name"] == name)


def imported_command(document: dict, name: str) -> dict:
    return next(c for c in document.get("data", document)["commands"] if c["name"] == name)


def current_live_tip_block_shape(document: dict) -> dict:
    """Exact live JSON: numeric weights are 0 and host-reordered properties differ from import."""
    result = copy.deepcopy(document)
    for name in NEW_TIP_BLOCK_ACTIONS:
        action = imported_action(result, name)
        action["collapsedGroups"] = action.pop("collapsedGroups")  # Host moves it after subActions.
        code = action["subActions"][0]
        byte_code = code.pop("byteCode")  # Host moves byteCode directly after references.
        reordered_code = {}
        for key, value in code.items():
            if key == "precompile":
                reordered_code["byteCode"] = byte_code
            reordered_code[key] = value
        action["subActions"][0] = reordered_code
        for native in action["subActions"][1:]:
            native["weight"] = 0
            if native.get("type") == 120:
                for group in native["subActions"]:
                    group["weight"] = 0
                    for nested in group["subActions"]:
                        nested["weight"] = 0
    return result


def main() -> None:
    assert POWERSHELL, "Windows PowerShell 5.1 is required"
    import_path = ROOT / "streamerbot" / "tipbot.sb"
    imported = contract.decode_sb(import_path.read_bytes())
    assert imported["version"] == 24 and len(imported["data"]["actions"]) == 11
    assert len(imported["data"]["commands"]) == 7
    original = fixture_document(imported)
    original_commands = fixture_commands(imported)
    expected, expected_commands = patched_document(original, original_commands, imported)

    with tempfile.TemporaryDirectory(prefix="tipbot-v2-fixture-", dir=ROOT / "tools") as directory:
        root = Path(directory)
        updater, package_import = make_package(root)
        legacy = make_legacy(root, original, original_commands)
        install = root / "disposable-install" / "TipStreamers.bot"
        source_before = snapshot_tree(legacy)

        # The only lock ever created is inside the disposable legacy host.
        legacy_lock = legacy / "Streamer.bot.exe.lock"
        legacy_lock.write_bytes(b"disposable lock")
        refused(invoke(updater, install, legacy, migrate=True), "host lock exists")
        assert not install.exists()
        legacy_lock.unlink()
        assert snapshot_tree(legacy) == source_before

        migration = invoke(updater, install, legacy, migrate=True)
        succeeded(migration)
        assert "Tip-block actions/commands/triggers added: 2/2/2" in migration.stdout
        assert snapshot_tree(legacy) == source_before, "migration changed a source byte"
        app = install / "app"
        tipbot = app / "TipBot"
        actions = app / "data" / "actions.json"
        migrated = read_actions(actions)
        assert migrated == expected, "migration semantic diff exceeds approved code/reference fields"
        assert len(migrated["actions"]) == len(original["actions"]) + 2
        assert migrated["queues"] == original["queues"]
        assert read_actions(app / "data" / "commands.json") == expected_commands
        assert sum(len(a.get("triggers", [])) for a in migrated["actions"]) == (
            sum(len(a.get("triggers", [])) for a in original["actions"]) + 2)
        assert (app / "data" / "auth.db").read_bytes() == (legacy / "data" / "auth.db").read_bytes()
        assert (app / "data" / "host-settings.json").read_bytes() == b"whole host copy marker"
        assert (tipbot / "data" / "tipbot.db").read_bytes() == (
            legacy / "TipBot" / "data" / "tipbot.db").read_bytes()
        assert read_actions(tipbot / "config" / "settings.json") == {"custom": "preserve me"}
        assert read_actions(tipbot / "config" / "extension.local.json") == {"custom": "preserve extension"}
        assert read_actions(tipbot / "config" / "extension.local.example.json") == {"enabled": False}
        for name in BIN_FILES:
            assert (tipbot / "bin" / name).read_bytes() == ("v2 package " + name).encode("ascii")
        assert (tipbot / "assets" / "rakiyana_avatar_icon.png").read_bytes() == b"custom broadcaster avatar"
        for name in ("marker/index.html", "assets/tip-button-inactive-112x50.png"):
            assert (tipbot / Path(name)).read_bytes() == ("package default " + name).encode("utf-8")
        assert (tipbot / "assets" / "custom-asset.bin").read_bytes() == b"custom asset survives deploy"
        assert (tipbot / "data" / "avatars" / "custom.png").read_bytes() == b"custom avatar cache"
        assert not (tipbot / "updater").exists() and not (tipbot / "backups").exists()
        for name in ("TipBotUpdater.exe", "TipBotUpdater.exe.config"):
            assert (install / "updater" / name).read_bytes() == (
                package_import.parent.parent / "updater" / name).read_bytes()

        manual = install / "backups" / "manual"
        migration_backups = list(manual.iterdir())
        assert len(migration_backups) == 1
        migration_backup = migration_backups[0]
        assert (migration_backup / "data" / "actions.json").read_bytes() == (
            legacy / "data" / "actions.json").read_bytes()
        assert snapshot_tree(migration_backup / "data") == snapshot_tree(legacy / "data")
        assert snapshot_tree(migration_backup / "TipBot") == snapshot_tree(legacy / "TipBot")
        sqlite_names = sorted(path.name for path in (install / "backups" / "sqlite").glob("*.db"))
        assert sqlite_names == [f"backup-{index:02d}.db" for index in range(2, 12)]
        assert not list(install.parent.glob(install.name + ".migrating-*"))

        destination_before_repeat = snapshot_tree(install)
        refused(invoke(updater, install, legacy, migrate=True), "destination already exists")
        assert snapshot_tree(legacy) == source_before
        assert snapshot_tree(install) == destination_before_repeat
        print("Migration: source byte-identical; destination atomic; repeat refused: PASS")
        print("Migration: auth/db/settings/avatar/custom assets, semantic actions, newest 10 DB backups: PASS")

        # Change package updater bytes: a normal update must not touch the installed root updater.
        package = package_import.parent.parent
        for name in ("TipBotUpdater.exe", "TipBotUpdater.exe.config"):
            (package / "updater" / name).write_bytes(("normal update must ignore " + name).encode("ascii"))
        root_updater_before = snapshot_tree(install / "updater")
        normal_original = fixture_document(imported)
        normal_original_commands = fixture_commands(imported)
        write_json(actions, normal_original)
        commands = app / "data" / "commands.json"
        write_json(commands, normal_original_commands)
        normal_original_bytes = actions.read_bytes()
        normal_original_commands_bytes = commands.read_bytes()

        first = invoke(updater, install, legacy)
        succeeded(first)
        assert "Tip-block actions/commands/triggers added: 2/2/2" in first.stdout
        first_bytes = actions.read_bytes()
        first_commands_bytes = commands.read_bytes()
        assert first_bytes.startswith(codecs.BOM_UTF8)
        assert read_actions(actions) == expected
        assert read_actions(commands) == expected_commands
        assert commands.read_bytes().startswith(codecs.BOM_UTF8)
        assert snapshot_tree(install / "updater") == root_updater_before
        assert (tipbot / "assets" / "rakiyana_avatar_icon.png").read_bytes() == b"custom broadcaster avatar"
        for name in ("marker/index.html", "assets/tip-button-inactive-112x50.png"):
            assert (tipbot / Path(name)).read_bytes() == ("package default " + name).encode("utf-8")
        assert read_actions(tipbot / "config" / "settings.json") == {"custom": "preserve me"}
        assert read_actions(tipbot / "config" / "extension.local.json") == {"custom": "preserve extension"}
        assert read_actions(tipbot / "config" / "extension.local.example.json") == {"enabled": False}
        for name in BIN_FILES:
            assert (tipbot / "bin" / name).read_bytes() == ("v2 package " + name).encode("ascii")
        normal_backups = sorted(path for path in manual.iterdir() if path != migration_backup)
        assert len(normal_backups) == 1
        first_backup = normal_backups[0]
        assert (first_backup / "data" / "actions.json").read_bytes() == normal_original_bytes
        assert (first_backup / "data" / "commands.json").read_bytes() == normal_original_commands_bytes
        assert (first_backup / "TipBot" / "assets" / "custom-asset.bin").read_bytes() == (
            b"custom asset survives deploy")

        # Exact current live shape: host JSON stores native weights as 0, whereas
        # tipbot.sb stores the same JSON numbers as 0.0. This must remain idempotent.
        write_json(actions, current_live_tip_block_shape(read_actions(actions)))
        first_bytes = actions.read_bytes()
        assert b'"weight":0,' in first_bytes
        for name in NEW_TIP_BLOCK_ACTIONS:
            live_action = imported_action(read_actions(actions), name)
            assert list(live_action)[-1] == "collapsedGroups"
            assert list(live_action["subActions"][0])[3] == "byteCode"
            assert all(type(native["weight"]) is int for native in live_action["subActions"][1:])
        numeric_commands = read_actions(commands)
        for name in NEW_TIP_BLOCK_COMMANDS:
            command = imported_command(numeric_commands, name)
            command["globalCooldown"] = 0.0
            command["userCooldown"] = 0.0
        write_json(commands, numeric_commands)
        first_commands_bytes = commands.read_bytes()
        assert b'"globalCooldown":0.0' in first_commands_bytes
        assert b'"userCooldown":0.0' in first_commands_bytes
        second = invoke(updater, install, legacy)
        succeeded(second)
        assert "Tip-block actions/commands/triggers added: 0/0/0" in second.stdout
        assert actions.read_bytes() == first_bytes, "second normal update was not byte-idempotent"
        assert commands.read_bytes() == first_commands_bytes, "second commands.json write was not byte-idempotent"
        assert read_actions(commands) == expected_commands
        assert snapshot_tree(install / "updater") == root_updater_before
        assert len(list(manual.iterdir())) == 3
        print("Normal update: derived app paths, default manual backups, root updater unchanged: PASS")
        print("Normal update: exact live property ordering/0 weights and command 0.0 cooldowns accepted byte-idempotently: PASS")

        live_mismatch = read_actions(actions)
        imported_action(live_mismatch, "TipBot Block Tips")["concurrent"] = True
        write_json(actions, live_mismatch)
        mismatch_bytes = actions.read_bytes()
        before_live_mismatch = snapshot_tree(install)
        live_mismatch_backup = root / "live-tip-block-mismatch-backup"
        refused(invoke(updater, install, legacy, backup=live_mismatch_backup),
                "existing tip-block action/command differs")
        assert snapshot_tree(install) == before_live_mismatch
        assert actions.read_bytes() == mismatch_bytes
        assert not live_mismatch_backup.exists()
        actions.write_bytes(first_bytes)
        print("Existing live tip-block true contract mismatch refused before backup/deploy: PASS")

        command_mismatch = read_actions(commands)
        imported_command(command_mismatch, "TipBot !остудить")["permittedGroups"] = ["Broadcaster"]
        write_json(commands, command_mismatch)
        command_mismatch_bytes = commands.read_bytes()
        before_command_mismatch = snapshot_tree(install)
        command_mismatch_backup = root / "live-tip-block-command-mismatch-backup"
        refused(invoke(updater, install, legacy, backup=command_mismatch_backup),
                "existing tip-block action/command differs")
        assert snapshot_tree(install) == before_command_mismatch
        assert commands.read_bytes() == command_mismatch_bytes
        assert not command_mismatch_backup.exists()
        commands.write_bytes(first_commands_bytes)
        print("Existing live tip-block true command mismatch refused before backup/deploy: PASS")

        malformed_cases = [
            ("trigger", lambda d: imported_action(d, "TipBot Block Tips")["triggers"][0].update(
                enabled=False), "trigger contract failed"),
            ("native-response", lambda d: next(
                s for s in imported_action(d, "TipBot Unblock Tips")["subActions"]
                if s.get("type") == 10).update(fallback=True), "native response layout failed"),
            ("command", lambda d: imported_command(d, "TipBot !остудить").update(
                permittedGroups=["Broadcaster"]), "command contract failed"),
            ("queue", lambda d: imported_action(d, "TipBot Unblock Tips").update(
                queue="wrong-disposable-queue"), "queue/concurrency/code contract failed"),
        ]
        for slug, mutation, message in malformed_cases:
            malformed = malformed_import(root / ("malformed-" + slug), imported, mutation)
            malformed_backup = root / ("malformed-" + slug + "-backup")
            before_malformed = snapshot_tree(install)
            refused(invoke(updater, install, legacy, import_path=malformed,
                           backup=malformed_backup), message)
            assert snapshot_tree(install) == before_malformed
            assert not malformed_backup.exists()
        print("Checksum-consistent malformed tip-block trigger/native/command/queue imports refused: PASS")

        # Deploy different disposable runtime/UI bytes, then fail before the profile write.
        # The outer normal-update rollback must restore both complete directory trees.
        failing_updater, failing_import = make_package(
            root / "post-deploy-failure", post_deploy_failure=True)
        failing_package = failing_import.parent.parent
        for name in BIN_FILES:
            (failing_package / "bin" / name).write_bytes(("failed update " + name).encode("ascii"))
        (failing_package / "overlay" / "index.html").write_bytes(b"failed update overlay UI")
        before_data = snapshot_tree(app / "data")
        before_tipbot = snapshot_tree(tipbot)
        assert (failing_package / "bin" / "TipBot.dll").read_bytes() != before_tipbot["bin/TipBot.dll"]
        assert (failing_package / "overlay" / "index.html").read_bytes() != before_tipbot["overlay/index.html"]
        rollback_backup = root / "post-deploy-failure-backup"
        failed_update = invoke(failing_updater, install, legacy, backup=rollback_backup)
        refused(failed_update, "restored byte-exactly")
        assert snapshot_tree(app / "data") == before_data
        assert snapshot_tree(tipbot) == before_tipbot
        assert snapshot_tree(rollback_backup / "data") == before_data
        assert snapshot_tree(rollback_backup / "TipBot") == before_tipbot
        assert actions.read_bytes() == first_bytes
        assert commands.read_bytes() == first_commands_bytes
        assert snapshot_tree(install / "updater") == root_updater_before
        print("Post-deploy failure: full app data + TipBot DLL/UI/profile byte-exact rollback: PASS")

        bad_import = root / "bad-import" / "tipbot.sb"
        bad_import.parent.mkdir()
        shutil.copy2(package_import, bad_import)
        good_hash = hashlib.sha256(package_import.read_bytes()).hexdigest()
        bad_hash = ("0" if good_hash[0] != "0" else "1") + good_hash[1:]
        Path(str(bad_import) + ".sha256").write_text(
            bad_hash + "  tipbot.sb\n", encoding="ascii")
        before_refusal = snapshot_tree(install)
        refused(invoke(updater, install, legacy, import_path=bad_import,
                       backup=root / "wrong-checksum-backup"), "checksum mismatch")
        assert snapshot_tree(install) == before_refusal
        assert not (root / "wrong-checksum-backup").exists()

        wrong_id = read_actions(actions)
        next(a for a in wrong_id["actions"] if a["name"] == "TipBot Admin Grant")["id"] = (
            "wrong-disposable-fixture-id")
        write_json(actions, wrong_id)
        wrong_id_bytes = actions.read_bytes()
        before_wrong_id = snapshot_tree(install)
        refused(invoke(updater, install, legacy, backup=root / "wrong-id-backup"),
                "wrong deterministic ID/name")
        assert snapshot_tree(install) == before_wrong_id
        assert actions.read_bytes() == wrong_id_bytes
        assert not (root / "wrong-id-backup").exists()
        actions.write_bytes(first_bytes)
        assert snapshot_tree(legacy) == source_before, "normal updates changed the legacy source"
        print("Wrong checksum and wrong deterministic ID refused before backup/deploy: PASS")

        alias_collision = copy.deepcopy(expected_commands)
        next(c for c in alias_collision["commands"] if c["id"] == "custom-command-preserved")["command"] = "!остудить"
        write_json(commands, alias_collision)
        collision_bytes = commands.read_bytes()
        before_collision = snapshot_tree(install)
        refused(invoke(updater, install, legacy, backup=root / "alias-collision-backup"),
                "already uses the !остудить alias")
        assert snapshot_tree(install) == before_collision
        assert commands.read_bytes() == collision_bytes
        assert not (root / "alias-collision-backup").exists()
        commands.write_bytes(first_commands_bytes)

        partial_commands = copy.deepcopy(expected_commands)
        partial_commands["commands"] = [
            c for c in partial_commands["commands"] if c["name"] != "TipBot !помиловать"]
        write_json(commands, partial_commands)
        partial_bytes = commands.read_bytes()
        before_partial = snapshot_tree(install)
        refused(invoke(updater, install, legacy, backup=root / "partial-state-backup"),
                "unsafe partial tip-block state")
        assert snapshot_tree(install) == before_partial
        assert commands.read_bytes() == partial_bytes
        assert not (root / "partial-state-backup").exists()
        commands.write_bytes(first_commands_bytes)
        assert snapshot_tree(legacy) == source_before
        print("Tip-block alias collisions and action/command partial states refused before writes: PASS")
        print("All hosts/packages are disposable; all invocations used -NoStart; no real lock was touched")


if __name__ == "__main__":
    main()
