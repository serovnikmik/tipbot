#!/usr/bin/env python3
"""Disposable native-command profile migration tests; never touches a live host."""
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
import build_tipbot_sb as build  # noqa: E402
import patch_live_central_reflection as contract  # noqa: E402
from build_patched_sb import encode_sb  # noqa: E402
from native_chat_schema import native_chat_response, native_response_guard  # noqa: E402

POWERSHELL = shutil.which("powershell.exe") or shutil.which("powershell")
OLD_CODE = "b2xkIGRpc3Bvc2FibGUgZml4dHVyZSBzb3VyY2U="
HOST_TRIGGERS = {"TipBot Chat Message", "TipBot Donation", "TipBot Startup"}
TIP_BLOCK_ACTIONS = {"TipBot Block Tips", "TipBot Unblock Tips"}
COMMAND_ACTIONS = {
    "TipBot Tip Command", "TipBot Balance Command", "TipBot Admin Grant",
    "TipBot Block Tips", "TipBot Unblock Tips",
}
# name, alias, location, action
LEGACY_COMMANDS = (
    ("TipBot !tip", "!tip", 1, "TipBot Tip Command"),
    ("TipBot !тип", "!тип", 1, "TipBot Tip Command"),
    ("TipBot !t", "!t", 1, "TipBot Tip Command"),
    ("TipBot !скокатипов", "!скокатипов", 1, "TipBot Balance Command"),
    ("TipBot !датьтипы", "!датьтипы", 0, "TipBot Admin Grant"),
    ("TipBot !остудить", "!остудить", 0, "TipBot Block Tips"),
    ("TipBot !помиловать", "!помиловать", 0, "TipBot Unblock Tips"),
)
LEGACY_COMMAND_NAMES = {item[0] for item in LEGACY_COMMANDS}
BIN_FILES = (
    "TipBot.dll", "System.Data.SQLite.dll", "e_sqlite3.dll",
    "System.Net.WebSockets.Client.dll", "System.Net.WebSockets.dll", "System.Runtime.Serialization.dll",
    "System.Runtime.Serialization.Formatters.dll", "System.Runtime.Serialization.Json.dll",
    "System.Runtime.Serialization.Primitives.dll", "System.Runtime.Serialization.Xml.dll",
)
PAYLOAD_FILES = (
    "overlay/index.html", "admin/index.html", "marker/index.html", "assets/tip-frame.png",
    "assets/tip-frame-empty.png", "assets/tip-button-inactive-112x50.png", "assets/rakiyana_avatar_icon.png",
    "assets/twitch-profile-icon.png", "assets/twitch-moderator-badge.png", "assets/fonts/radiance-light.otf", "assets/Ui_coins.mp3",
)


def write_json(path: Path, value: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(codecs.BOM_UTF8 + json.dumps(
        value, ensure_ascii=False, separators=(",", ":")).encode("utf-8"))


def read_json(path: Path) -> dict:
    return json.loads(path.read_bytes().decode("utf-8-sig"))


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


def imported_action(document: dict, name: str) -> dict:
    return next(a for a in document.get("data", document)["actions"] if a["name"] == name)


def imported_command(document: dict, name: str) -> dict:
    return next(c for c in document.get("data", document)["commands"] if c["name"] == name)


def make_package(root: Path, imported: dict, *, post_deploy_failure: bool = False) -> tuple[Path, Path]:
    package = root / "package"
    tools = package / "tools"
    tools.mkdir(parents=True)
    shutil.copy2(ROOT / "tools" / "update_tipbot.ps1", tools / "update_tipbot.ps1")
    deploy_source = (ROOT / "tools" / "deploy_tipbot.ps1").read_text(encoding="utf-8")
    process_check = "Get-Process -Name 'Streamer.bot' -ErrorAction SilentlyContinue"
    assert process_check in deploy_source
    deploy_source = deploy_source.replace(process_check, "@()")
    if post_deploy_failure:
        deploy_source += """

# Disposable regression injection: deploy succeeds, then profile access fails.
$injectedCommands = Join-Path $InstallRoot 'app\\data\\commands.json'
Remove-Item -LiteralPath $injectedCommands -Force
New-Item -ItemType Directory -Path $injectedCommands | Out-Null
"""
    (tools / "deploy_tipbot.ps1").write_text(deploy_source, encoding="utf-8")
    import_path = package / "streamerbot" / "tipbot.sb"
    import_path.parent.mkdir(parents=True)
    payload = encode_sb(imported)
    import_path.write_bytes(payload)
    Path(str(import_path) + ".sha256").write_text(
        hashlib.sha256(payload).hexdigest() + "  tipbot.sb\n", encoding="ascii")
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


def legacy_command(name: str, alias: str, location: int) -> dict:
    return {
        "id": build.fixed_id("command", name), "name": name, "enabled": True, "include": True,
        "mode": 0, "command": alias, "regexExplicitCapture": False, "location": location,
        "ignoreBotAccount": True, "ignoreInternal": True, "sources": 1,
        "persistCounter": False, "persistUserCounter": False, "caseSensitive": False,
        "globalCooldown": 0, "userCooldown": 0, "group": "TipBot", "grantType": 0,
        "permittedUsers": [], "permittedGroups": ["Broadcaster", "Moderator"] if location == 0 else [],
    }


def legacy_trigger(action_name: str, command_id: str, index: int) -> dict:
    key = action_name if index == 0 else action_name + ":" + command_id
    return {
        "commandId": command_id, "id": build.fixed_id("trigger", key), "type": 401,
        "enabled": True, "exclusions": [],
    }


def fixture_commands(*, extended: bool = True) -> dict:
    definitions = LEGACY_COMMANDS if extended else LEGACY_COMMANDS[:5]
    return {
        "version": 24,
        "commands": [legacy_command(name, alias, location) for name, alias, location, _ in definitions] + [{
            "id": "custom-command-preserved", "name": "Custom command preserved", "command": "!custom",
            "enabled": True, "globalCooldown": 0, "userCooldown": 0,
        }],
        "customRoot": {"keep": "commands"},
    }


def fixture_document(imported: dict, *, extended: bool = True) -> dict:
    document = {
        "version": 24,
        "actions": [copy.deepcopy(a) for a in imported["data"]["actions"]
                    if extended or a["name"] not in TIP_BLOCK_ACTIONS],
        "queues": copy.deepcopy(imported["data"]["queues"]) + [
            {"id": "queue-preserved", "name": "Queue preserved"}],
        "timers": [{"id": "timer-preserved", "enabled": True}],
        "customRoot": {"keep": "yes"},
    }
    by_action: dict[str, list[tuple[str, int]]] = {}
    definitions = LEGACY_COMMANDS if extended else LEGACY_COMMANDS[:5]
    for name, _, _, action_name in definitions:
        by_action.setdefault(action_name, []).append((name, len(by_action.get(action_name, []))))
    for action in document["actions"]:
        name = action["name"]
        if action.get("id") == contract.CENTRAL[1]:
            block = next(s for s in action["subActions"] if s.get("type") == 99999)
            block["byteCode"] = OLD_CODE
            block["references"] = [contract.MSCORLIB]
        elif name in contract.CURRENT_WRAPPERS or name in TIP_BLOCK_ACTIONS:
            block = next(s for s in action["subActions"] if s.get("type") == 99999)
            block["byteCode"] = OLD_CODE
        if name == "TipBot Chat Message":
            action["subActions"] = action["subActions"][:1]
        if name in by_action:
            action["triggers"] = [
                legacy_trigger(name, build.fixed_id("command", command_name), index)
                for command_name, index in by_action[name]
            ]
            action["subActions"] += [native_response_guard(name), native_chat_response(name)]
        if name in HOST_TRIGGERS:
            action.setdefault("triggers", []).append(
                {"id": "fixture-host-" + name, "type": 0, "enabled": True})
    document["actions"].append({
        "id": "custom-action-preserved", "name": "Custom action preserved",
        "subActions": [{"id": "da-response-preserved", "type": 10, "text": "DA preserved"}],
        "triggers": [{"id": "custom-trigger-preserved", "type": 0}],
        "donationAlerts": {"preserve": True},
    })
    return document


def patched_document(original: dict, original_commands: dict, imported: dict) -> tuple[dict, dict]:
    expected = copy.deepcopy(original)
    expected_commands = copy.deepcopy(original_commands)
    imported_actions = imported["data"]["actions"]
    for action in expected["actions"]:
        name = action["name"]
        if action.get("id") == contract.CENTRAL[1]:
            source = next(a for a in imported_actions if a["id"] == contract.CENTRAL[1])
            target_block = next(s for s in action["subActions"] if s.get("type") == 99999)
            source_block = next(s for s in source["subActions"] if s.get("type") == 99999)
            target_block["byteCode"] = source_block["byteCode"]
            target_block["references"] = copy.deepcopy(source_block["references"])
        elif name in contract.CURRENT_WRAPPERS or name in TIP_BLOCK_ACTIONS:
            source = imported_action(imported, name)
            target_block = next(s for s in action["subActions"] if s.get("type") == 99999)
            source_block = next(s for s in source["subActions"] if s.get("type") == 99999)
            target_block["byteCode"] = source_block["byteCode"]
        if name in COMMAND_ACTIONS:
            action["triggers"] = []
            action["subActions"] = action["subActions"][:1]
        elif name == "TipBot Chat Message" and len(action["subActions"]) == 1:
            source = imported_action(imported, name)
            action["subActions"] += copy.deepcopy(source["subActions"][1:])
    present = {a["name"] for a in expected["actions"]}
    for source in imported_actions:
        if source["name"] in TIP_BLOCK_ACTIONS and source["name"] not in present:
            expected["actions"].append(copy.deepcopy(source))
    expected_commands["commands"] = [
        c for c in expected_commands["commands"] if c["name"] not in LEGACY_COMMAND_NAMES]
    return expected, expected_commands


def assert_final_profile(actual: dict, actual_commands: dict, original: dict,
                         original_commands: dict, imported: dict) -> None:
    tipbot = [a for a in actual["actions"] if a.get("group") == "TipBot"]
    assert len(tipbot) == 11
    assert not [c for c in actual_commands["commands"] if c["name"] in LEGACY_COMMAND_NAMES]
    assert not [t for a in tipbot for t in a.get("triggers", []) if t.get("type") == 401]
    responses = [(a["name"], s) for a in tipbot for s in a["subActions"] if s.get("type") == 10]
    assert len(responses) == 1 and responses[0][0] == "TipBot Chat Message"
    chat = imported_action(actual, "TipBot Chat Message")
    assert [s["type"] for s in chat["subActions"]] == [99999, 120, 10]
    assert chat["subActions"][1] == native_response_guard("TipBot Chat Message")
    assert chat["subActions"][2] == native_chat_response("TipBot Chat Message")
    assert len(chat["triggers"]) == 1
    assert chat["triggers"] == imported_action(original, "TipBot Chat Message")["triggers"]
    for name in COMMAND_ACTIONS:
        action = imported_action(actual, name)
        assert [s["type"] for s in action["subActions"]] == [99999]
        assert action["triggers"] == []
    original_custom = next(a for a in original["actions"] if a["id"] == "custom-action-preserved")
    assert next(a for a in actual["actions"] if a["id"] == "custom-action-preserved") == original_custom
    assert actual["queues"] == original["queues"] and actual["timers"] == original["timers"]
    assert actual["customRoot"] == original["customRoot"]
    assert actual_commands["commands"] == [
        c for c in original_commands["commands"] if c["name"] not in LEGACY_COMMAND_NAMES]
    assert actual_commands["customRoot"] == original_commands["customRoot"]
    # The unrelated DonationAlerts response is not the generic TipBot dispatcher.
    assert any(s.get("type") == 10 for a in actual["actions"] if a["id"] == "custom-action-preserved"
               for s in a["subActions"])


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
    generation = tipbot / "data" / "streamer-avatar" / "11111111-1111-1111-1111-111111111111"
    generation.mkdir(parents=True)
    (generation / "original.png").write_bytes(b"full original avatar")
    (generation / "cropped.png").write_bytes(b"cropped avatar")
    (generation / "crop.json").write_bytes(b"{}")
    (generation.parent / "current.txt").write_text("11111111-1111-1111-1111-111111111111", encoding="ascii")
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


def current_live_shape(document: dict) -> dict:
    """Host-reordered properties and numeric zero weights remain semantically identical."""
    result = copy.deepcopy(document)
    action = imported_action(result, "TipBot Chat Message")
    action["collapsedGroups"] = action.pop("collapsedGroups")
    code = action["subActions"][0]
    byte_code = code.pop("byteCode")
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
    imported = build.build()
    build.validate(imported, encode_sb(imported))
    assert len(imported["data"]["actions"]) == 11 and imported["data"]["commands"] == []
    assert not [t for a in imported["data"]["actions"] for t in a["triggers"] if t.get("type") == 401]
    original = fixture_document(imported)
    original_commands = fixture_commands()
    expected, expected_commands = patched_document(original, original_commands, imported)

    with tempfile.TemporaryDirectory(prefix="tipbot-command-migration-", dir=ROOT / "tools") as directory:
        root = Path(directory)
        updater, package_import = make_package(root, imported)
        legacy = make_legacy(root, original, original_commands)
        install = root / "disposable-install" / "TipStreamers.bot"
        source_before = snapshot_tree(legacy)

        legacy_lock = legacy / "Streamer.bot.exe.lock"
        legacy_lock.write_bytes(b"disposable lock")
        refused(invoke(updater, install, legacy, migrate=True), "host lock exists")
        assert not install.exists()
        legacy_lock.unlink()
        assert snapshot_tree(legacy) == source_before

        migration = invoke(updater, install, legacy, migrate=True)
        succeeded(migration)
        assert "commands/triggers removed 7/7" in migration.stdout
        assert "old response tails removed 5; generic responses added 1" in migration.stdout
        assert snapshot_tree(legacy) == source_before
        app = install / "app"
        tipbot = app / "TipBot"
        actions = app / "data" / "actions.json"
        commands = app / "data" / "commands.json"
        migrated = read_json(actions)
        assert migrated == expected
        assert read_json(commands) == expected_commands
        assert_final_profile(migrated, read_json(commands), original, original_commands, imported)
        assert len(migrated["actions"]) == len(original["actions"])
        assert len(read_json(commands)["commands"]) == len(original_commands["commands"]) - 7
        assert sum(len(a.get("triggers", [])) for a in migrated["actions"]) == (
            sum(len(a.get("triggers", [])) for a in original["actions"]) - 7)
        assert (app / "data" / "auth.db").read_bytes() == (legacy / "data" / "auth.db").read_bytes()
        assert (app / "data" / "host-settings.json").read_bytes() == b"whole host copy marker"
        assert (tipbot / "data" / "tipbot.db").read_bytes() == (
            legacy / "TipBot" / "data" / "tipbot.db").read_bytes()
        assert read_json(tipbot / "config" / "settings.json") == {"custom": "preserve me"}
        assert read_json(tipbot / "config" / "extension.local.json") == {"custom": "preserve extension"}
        assert read_json(tipbot / "config" / "extension.local.example.json") == {"enabled": False}
        for name in BIN_FILES:
            assert (tipbot / "bin" / name).read_bytes() == ("v2 package " + name).encode("ascii")
        assert (tipbot / "assets" / "rakiyana_avatar_icon.png").read_bytes() == b"custom broadcaster avatar"
        for name in ("marker/index.html", "assets/tip-button-inactive-112x50.png"):
            assert (tipbot / Path(name)).read_bytes() == ("package default " + name).encode("utf-8")
        assert (tipbot / "assets" / "custom-asset.bin").read_bytes() == b"custom asset survives deploy"
        assert (tipbot / "data" / "avatars" / "custom.png").read_bytes() == b"custom avatar cache"
        generation = tipbot / "data" / "streamer-avatar" / "11111111-1111-1111-1111-111111111111"
        assert (generation / "original.png").read_bytes() == b"full original avatar"
        assert (generation / "cropped.png").read_bytes() == b"cropped avatar"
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
        print("Migration: 7 commands/7 type-401 triggers/5 tails removed; one generic response; source unchanged: PASS")

        package = package_import.parent.parent
        for name in ("TipBotUpdater.exe", "TipBotUpdater.exe.config"):
            (package / "updater" / name).write_bytes(("normal update must ignore " + name).encode("ascii"))
        root_updater_before = snapshot_tree(install / "updater")
        write_json(actions, original)
        write_json(commands, original_commands)
        normal_original_bytes = actions.read_bytes()
        normal_original_commands_bytes = commands.read_bytes()

        first = invoke(updater, install, legacy)
        succeeded(first)
        assert "commands/triggers removed 7/7" in first.stdout
        first_bytes = actions.read_bytes()
        first_commands_bytes = commands.read_bytes()
        assert first_bytes.startswith(codecs.BOM_UTF8) and first_commands_bytes.startswith(codecs.BOM_UTF8)
        assert read_json(actions) == expected and read_json(commands) == expected_commands
        assert_final_profile(read_json(actions), read_json(commands), original, original_commands, imported)
        assert snapshot_tree(install / "updater") == root_updater_before
        normal_backups = sorted(path for path in manual.iterdir() if path != migration_backup)
        assert len(normal_backups) == 1
        first_backup = normal_backups[0]
        assert (first_backup / "data" / "actions.json").read_bytes() == normal_original_bytes
        assert (first_backup / "data" / "commands.json").read_bytes() == normal_original_commands_bytes
        assert (first_backup / "TipBot" / "assets" / "custom-asset.bin").read_bytes() == b"custom asset survives deploy"

        write_json(actions, current_live_shape(read_json(actions)))
        first_bytes = actions.read_bytes()
        assert b'"weight":0,' in first_bytes
        live_chat = imported_action(read_json(actions), "TipBot Chat Message")
        assert list(live_chat)[-1] == "collapsedGroups"
        assert list(live_chat["subActions"][0])[3] == "byteCode"
        numeric_commands = read_json(commands)
        numeric_commands["commands"][0]["globalCooldown"] = 0.0
        numeric_commands["commands"][0]["userCooldown"] = 0.0
        write_json(commands, numeric_commands)
        first_commands_bytes = commands.read_bytes()
        second = invoke(updater, install, legacy)
        succeeded(second)
        assert "commands/triggers removed 0/0" in second.stdout
        assert "old response tails removed 0; generic responses added 0" in second.stdout
        assert actions.read_bytes() == first_bytes, "second update was not byte-idempotent"
        assert commands.read_bytes() == first_commands_bytes, "second commands write was not byte-idempotent"
        assert snapshot_tree(install / "updater") == root_updater_before
        print("Normal update: final 0 native commands/0 type-401, unrelated preserved, byte-idempotent: PASS")

        # A complete v2.0.7-shaped profile is also recognized: five commands and
        # three response tails are migrated and the two code-only wrappers are added.
        base_original = fixture_document(imported, extended=False)
        base_commands = fixture_commands(extended=False)
        base_expected, base_expected_commands = patched_document(
            base_original, base_commands, imported)
        write_json(actions, base_original)
        write_json(commands, base_commands)
        base_update = invoke(updater, install, legacy)
        succeeded(base_update)
        assert "actions added 2; commands/triggers removed 5/5" in base_update.stdout
        assert "old response tails removed 3; generic responses added 1" in base_update.stdout
        assert read_json(actions) == base_expected
        assert read_json(commands) == base_expected_commands
        assert_final_profile(read_json(actions), read_json(commands), base_original, base_commands, imported)
        first_bytes = actions.read_bytes()
        first_commands_bytes = commands.read_bytes()
        expected, expected_commands = base_expected, base_expected_commands
        original, original_commands = base_original, base_commands
        print("Legacy five-command profile: 2 code-only actions added, 5 bindings/3 tails removed: PASS")

        # Partial and unknown states are refused before backup/deploy/writes.
        partial_commands = fixture_commands()
        partial_commands["commands"] = [c for c in partial_commands["commands"] if c["name"] != "TipBot !tip"]
        write_json(actions, fixture_document(imported))
        write_json(commands, partial_commands)
        before_partial = snapshot_tree(install)
        refused(invoke(updater, install, legacy, backup=root / "partial-backup"),
                "Unsafe partial TipBot native-command state")
        assert snapshot_tree(install) == before_partial and not (root / "partial-backup").exists()
        actions.write_bytes(first_bytes)
        commands.write_bytes(first_commands_bytes)

        duplicate_host = copy.deepcopy(original)
        imported_action(duplicate_host, "TipBot Chat Message")["triggers"].append(
            {"id": "duplicate-disposable-host", "type": 0})
        write_json(actions, duplicate_host)
        write_json(commands, original_commands)
        before_host = snapshot_tree(install)
        refused(invoke(updater, install, legacy, backup=root / "host-backup"),
                "Required manual host trigger count")
        assert snapshot_tree(install) == before_host and not (root / "host-backup").exists()
        actions.write_bytes(first_bytes)
        commands.write_bytes(first_commands_bytes)

        unknown_legacy = fixture_document(imported)
        next(s for s in imported_action(unknown_legacy, "TipBot Tip Command")["subActions"]
             if s.get("type") == 10)["fallback"] = True
        write_json(actions, unknown_legacy)
        write_json(commands, fixture_commands())
        before_unknown = snapshot_tree(install)
        refused(invoke(updater, install, legacy, backup=root / "unknown-backup"),
                "native empty-response guard/send layout differs")
        assert snapshot_tree(install) == before_unknown and not (root / "unknown-backup").exists()
        actions.write_bytes(first_bytes)
        commands.write_bytes(first_commands_bytes)
        print("Partial commands, duplicate manual Chat trigger, unknown legacy response refused before writes: PASS")

        malformed_cases = [
            ("command", lambda d: d["data"]["commands"].append({"id": "bad"}), "zero native commands"),
            ("response", lambda d: next(
                s for s in imported_action(d, "TipBot Chat Message")["subActions"]
                if s.get("type") == 10).update(fallback=True), "native empty-response guard/send layout differs"),
            ("tail", lambda d: imported_action(d, "TipBot Tip Command")["subActions"].append(
                native_chat_response("TipBot Tip Command")), "must be code-only"),
            ("trigger", lambda d: imported_action(d, "TipBot Chat Message")["triggers"].append(
                {"id": "bad", "type": 0}), "host triggers are manual"),
        ]
        for slug, mutation, message in malformed_cases:
            malformed = malformed_import(root / ("malformed-" + slug), imported, mutation)
            malformed_backup = root / ("malformed-" + slug + "-backup")
            before_malformed = snapshot_tree(install)
            refused(invoke(updater, install, legacy, import_path=malformed, backup=malformed_backup), message)
            assert snapshot_tree(install) == before_malformed and not malformed_backup.exists()
        print("Malformed import command/trigger/old tail/generic response contracts refused: PASS")

        # Deploy different disposable runtime/UI bytes, then fail before profile write.
        failing_updater, failing_import = make_package(
            root / "post-deploy-failure", imported, post_deploy_failure=True)
        failing_package = failing_import.parent.parent
        for name in BIN_FILES:
            (failing_package / "bin" / name).write_bytes(("failed update " + name).encode("ascii"))
        (failing_package / "overlay" / "index.html").write_bytes(b"failed update overlay UI")
        before_data = snapshot_tree(app / "data")
        before_tipbot = snapshot_tree(tipbot)
        rollback_backup = root / "post-deploy-failure-backup"
        failed_update = invoke(failing_updater, install, legacy, backup=rollback_backup)
        refused(failed_update, "restored byte-exactly")
        assert snapshot_tree(app / "data") == before_data
        assert snapshot_tree(tipbot) == before_tipbot
        assert snapshot_tree(rollback_backup / "data") == before_data
        assert snapshot_tree(rollback_backup / "TipBot") == before_tipbot
        assert actions.read_bytes() == first_bytes and commands.read_bytes() == first_commands_bytes
        assert snapshot_tree(install / "updater") == root_updater_before
        print("Post-deploy failure: complete data + TipBot/profile byte-exact rollback: PASS")

        bad_import = root / "bad-import" / "tipbot.sb"
        bad_import.parent.mkdir()
        shutil.copy2(package_import, bad_import)
        good_hash = hashlib.sha256(package_import.read_bytes()).hexdigest()
        bad_hash = ("0" if good_hash[0] != "0" else "1") + good_hash[1:]
        Path(str(bad_import) + ".sha256").write_text(bad_hash + "  tipbot.sb\n", encoding="ascii")
        before_refusal = snapshot_tree(install)
        refused(invoke(updater, install, legacy, import_path=bad_import,
                       backup=root / "wrong-checksum-backup"), "checksum mismatch")
        assert snapshot_tree(install) == before_refusal
        assert not (root / "wrong-checksum-backup").exists()

        wrong_id = read_json(actions)
        imported_action(wrong_id, "TipBot Admin Grant")["id"] = "wrong-disposable-fixture-id"
        write_json(actions, wrong_id)
        wrong_id_bytes = actions.read_bytes()
        before_wrong_id = snapshot_tree(install)
        refused(invoke(updater, install, legacy, backup=root / "wrong-id-backup"),
                "wrong deterministic ID/name")
        assert snapshot_tree(install) == before_wrong_id and actions.read_bytes() == wrong_id_bytes
        assert not (root / "wrong-id-backup").exists()
        actions.write_bytes(first_bytes)
        assert snapshot_tree(legacy) == source_before
        print("Wrong checksum/deterministic ID refused; all fixtures disposable; -NoStart everywhere: PASS")


if __name__ == "__main__":
    main()
