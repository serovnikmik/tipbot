#!/usr/bin/env python3
"""Create and validate a deterministic, secret-free TipBot friend release."""
from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import sys
import zipfile
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parent.parent
DEPLOY = ROOT / "deploy"
STAGE = DEPLOY / "TipBot"
ARCHIVE = DEPLOY / "TipBot-friend-release.zip"
ARCHIVE_SHA256 = DEPLOY / "TipBot-friend-release.zip.sha256"
ZIP_ROOT = "TipBot"
FIXED_ZIP_TIME = (1980, 1, 1, 0, 0, 0)

# Only reviewed runtime/distributable inputs are eligible for staging.
PACKAGE_FILES = {
    "START_HERE_RU.md": "START_HERE_RU.md",
    "UPDATE_RU.md": "UPDATE_RU.md",
    "GITHUB_RELEASE_RU.md": "GITHUB_RELEASE_RU.md",
    "MIGRATE_RU.md": "MIGRATE_RU.md",
    "README.md": "README.md",
    "CHANGELOG_RU.md": "CHANGELOG_RU.md",
    "COMMANDS_RU.md": "COMMANDS_RU.md",
    "THIRD_PARTY_NOTICES.md": "THIRD_PARTY_NOTICES.md",
    "src/TipBot/bin/x64/Release/net48/TipBot.dll": "bin/TipBot.dll",
    "src/TipBot/bin/x64/Release/net48/System.Data.SQLite.dll": "bin/System.Data.SQLite.dll",
    "src/TipBot/bin/x64/Release/net48/e_sqlite3.dll": "bin/e_sqlite3.dll",
    "src/TipBot/bin/x64/Release/net48/System.Net.WebSockets.Client.dll": "bin/System.Net.WebSockets.Client.dll",
    "src/TipBot/bin/x64/Release/net48/System.Net.WebSockets.dll": "bin/System.Net.WebSockets.dll",
    "src/TipBot/bin/x64/Release/net48/System.Runtime.Serialization.dll": "bin/System.Runtime.Serialization.dll",
    "src/TipBot/bin/x64/Release/net48/System.Runtime.Serialization.Formatters.dll": "bin/System.Runtime.Serialization.Formatters.dll",
    "src/TipBot/bin/x64/Release/net48/System.Runtime.Serialization.Json.dll": "bin/System.Runtime.Serialization.Json.dll",
    "src/TipBot/bin/x64/Release/net48/System.Runtime.Serialization.Primitives.dll": "bin/System.Runtime.Serialization.Primitives.dll",
    "src/TipBot/bin/x64/Release/net48/System.Runtime.Serialization.Xml.dll": "bin/System.Runtime.Serialization.Xml.dll",
    "src/TipBotUpdater/bin/x64/Release/net48/TipBotUpdater.exe": "updater/TipBotUpdater.exe",
    "src/TipBotUpdater/bin/x64/Release/net48/TipBotUpdater.exe.config": "updater/TipBotUpdater.exe.config",
    "config/settings.json": "config/settings.json",
    "config/extension.local.example.json": "config/extension.local.example.json",
    "overlay/index.html": "overlay/index.html",
    "admin/index.html": "admin/index.html",
    "marker/index.html": "marker/index.html",
    "assets/tip-frame.png": "assets/tip-frame.png",
    "assets/tip-button-inactive-112x50.png": "assets/tip-button-inactive-112x50.png",
    "assets/tip-frame-empty.png": "assets/tip-frame-empty.png",
    "assets/rakiyana_avatar_icon.png": "assets/rakiyana_avatar_icon.png",
    "assets/twitch-profile-icon.png": "assets/twitch-profile-icon.png",
    "assets/twitch-moderator-badge.png": "assets/twitch-moderator-badge.png",
    "assets/fonts/radiance-light.otf": "assets/fonts/radiance-light.otf",
    "assets/Ui_coins.mp3": "assets/Ui_coins.mp3",
    "streamerbot/install.patched.sb": "streamerbot/install.patched.sb",
    "streamerbot/install.patched.sb.sha256": "streamerbot/install.patched.sb.sha256",
    "streamerbot/tipbot.sb": "streamerbot/tipbot.sb",
    "streamerbot/tipbot.sb.sha256": "streamerbot/tipbot.sb.sha256",
    "tools/deploy_tipbot.ps1": "tools/deploy_tipbot.ps1",
    "tools/update_tipbot.ps1": "tools/update_tipbot.ps1",
    "streamerbot/CPH_API.md": "docs/CPH_API.md",
    "streamerbot/VALIDATION.md": "docs/VALIDATION.md",
    "third_party/streamer.bot-donationAlerts/README.md": "docs/DonationAlerts-Upstream.md",
    "third_party/PROVENANCE.md": "docs/PROVENANCE.md",
    "third_party/streamer.bot-donationAlerts/LICENSE": "licenses/DonationAlerts-MIT.txt",
    "third_party/SQLite-LICENSE.txt": "licenses/SQLite-Public-Domain.txt",
    "third_party/System.Data.SQLite-LICENSE.txt": "licenses/System.Data.SQLite-Public-Domain.txt",
}

FORBIDDEN_PARTS = {
    ".git", ".dotnet-home", ".nuget", "__pycache__", "packages", "obj",
    "data", "backups", "backup", "logs", "log", "tests", "test",
}
FORBIDDEN_SUFFIXES = {
    ".db", ".sqlite", ".sqlite3", ".log", ".bak", ".tmp", ".pyc",
    ".nupkg", ".pdb", ".env",
}


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def sha256_file(path: Path) -> str:
    return sha256_bytes(path.read_bytes())


def relative_files(root: Path) -> dict[str, Path]:
    result: dict[str, Path] = {}
    for path in root.rglob("*"):
        if path.is_symlink():
            raise SystemExit(f"Symbolic links are not allowed: {path}")
        if path.is_file():
            result[path.relative_to(root).as_posix()] = path
        elif not path.is_dir():
            raise SystemExit(f"Unsupported filesystem entry: {path}")
    return result


def validate_relative_name(name: str) -> None:
    path = PurePosixPath(name)
    if path.is_absolute() or ".." in path.parts or not path.parts:
        raise SystemExit(f"Unsafe release path: {name}")
    lowered = [part.lower() for part in path.parts]
    if any(part in FORBIDDEN_PARTS for part in lowered):
        raise SystemExit(f"Forbidden runtime/build path in release: {name}")
    if any(part == "auth.db" or "token" in part for part in lowered):
        raise SystemExit(f"Forbidden authentication/token file in release: {name}")
    if any(part.startswith("global") and part.endswith(".json") for part in lowered):
        raise SystemExit(f"Personal global variables are not distributable: {name}")
    suffix = path.suffix.lower()
    if suffix in FORBIDDEN_SUFFIXES or name.lower().endswith((".db-wal", ".db-shm", ".db-journal")):
        raise SystemExit(f"Forbidden database/cache/log file in release: {name}")


def verify_sb_checksums() -> None:
    for name in ("install.patched.sb", "tipbot.sb"):
        artifact = STAGE / "streamerbot" / name
        checksum_file = artifact.with_name(artifact.name + ".sha256")
        fields = checksum_file.read_text(encoding="ascii").strip().split()
        if len(fields) != 2 or fields[1] != name or fields[0] != sha256_file(artifact):
            raise SystemExit(f"Checksum mismatch: {name}")


def verify_font() -> None:
    font = STAGE / "assets" / "fonts" / "radiance-light.otf"
    data = font.read_bytes()
    if len(data) != 64268 or sha256_bytes(data) != "19a0c9abe9821ee4f637eec7ca6120a49e64330239fdd2588108bcc80b79eb02":
        raise SystemExit("Pinned Radiance Light font size or SHA256 mismatch")


def verify_marker() -> None:
    runtime_png = STAGE / "assets" / "tip-button-inactive-112x50.png"
    production_png = ROOT / "extension" / "assets" / "tip-button-inactive-112x50.png"
    if runtime_png.read_bytes() != production_png.read_bytes():
        raise SystemExit("OBS marker PNG differs from the production inactive Extension asset")
    marker = (STAGE / "marker" / "index.html").read_text(encoding="utf-8")
    lowered = marker.lower()
    if ("opacity:.85" not in marker or "100% 100%" not in marker
            or "<script" in lowered or "fetch(" in lowered or "twitch.ext" in lowered):
        raise SystemExit("OBS marker HTML violates the inactive/no-script contract")


def verify_settings() -> None:
    settings = json.loads((STAGE / "config" / "settings.json").read_text(encoding="utf-8"))
    expected = {
        "targetCurrency", "donationUnitRub", "paidTipsPerUnit", "freeBalanceCap",
        "streamerName", "keywords", "busyTimeoutMilliseconds",
    }
    if set(settings) != expected:
        raise SystemExit("settings.json contains missing or unexpected fields")
    if settings["targetCurrency"] != "RUB":
        raise SystemExit("Friend release must retain the supported RUB configuration")


def manifest_text(files: dict[str, Path]) -> str:
    return "".join(f"{sha256_file(files[name])}  {name}\n" for name in sorted(files))


def verify_manifest(files: dict[str, Path]) -> None:
    manifest = STAGE / "MANIFEST.sha256"
    lines = manifest.read_text(encoding="ascii").splitlines()
    expected_names = sorted(set(files) - {"MANIFEST.sha256"})
    parsed: dict[str, str] = {}
    for line in lines:
        digest, separator, name = line.partition("  ")
        if not separator or not name or name in parsed:
            raise SystemExit("Malformed or duplicate MANIFEST.sha256 entry")
        parsed[name] = digest
    if sorted(parsed) != expected_names:
        raise SystemExit("MANIFEST.sha256 file list does not match staging")
    for name, digest in parsed.items():
        if digest != sha256_file(files[name]):
            raise SystemExit(f"MANIFEST.sha256 mismatch: {name}")
    payload_files = {name: path for name, path in files.items() if name != "MANIFEST.sha256"}
    if manifest_text(payload_files) != manifest.read_text(encoding="ascii"):
        raise SystemExit("MANIFEST.sha256 is not deterministic")


def validate_staging() -> dict[str, Path]:
    files = relative_files(STAGE)
    expected = set(PACKAGE_FILES.values()) | {"MANIFEST.sha256"}
    if set(files) != expected:
        missing = sorted(expected - set(files))
        extra = sorted(set(files) - expected)
        raise SystemExit(f"Staging file-list mismatch; missing={missing}, extra={extra}")
    for name in files:
        validate_relative_name(name)
    verify_sb_checksums()
    verify_settings()
    verify_font()
    verify_marker()
    verify_manifest(files)
    return files


def build_staging() -> None:
    # Never clean an arbitrary path: STAGE is a fixed child of this project's deploy directory.
    if STAGE.parent != DEPLOY or STAGE.name != ZIP_ROOT:
        raise SystemExit("Refusing to clean an unexpected staging path")
    if STAGE.exists():
        shutil.rmtree(STAGE)
    STAGE.mkdir(parents=True)
    for source_name, destination_name in PACKAGE_FILES.items():
        source = ROOT / source_name
        if not source.is_file():
            raise SystemExit(f"Required package input is missing: {source_name}")
        destination = STAGE / destination_name
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source, destination)

    files = relative_files(STAGE)
    (STAGE / "MANIFEST.sha256").write_text(manifest_text(files), encoding="ascii", newline="\n")


def write_archive(files: dict[str, Path]) -> None:
    ARCHIVE.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(
        ARCHIVE, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9
    ) as output:
        for name in sorted(files):
            info = zipfile.ZipInfo(f"{ZIP_ROOT}/{name}", FIXED_ZIP_TIME)
            info.compress_type = zipfile.ZIP_DEFLATED
            info.create_system = 3
            info.external_attr = 0o100644 << 16
            output.writestr(info, files[name].read_bytes(), compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)
    ARCHIVE_SHA256.write_text(
        f"{sha256_file(ARCHIVE)}  {ARCHIVE.name}\n", encoding="ascii", newline="\n"
    )


def validate_archive(files: dict[str, Path]) -> None:
    expected = {f"{ZIP_ROOT}/{name}" for name in files}
    with zipfile.ZipFile(ARCHIVE, "r") as archive:
        infos = archive.infolist()
        names = {info.filename for info in infos}
        if len(names) != len(infos) or names != expected:
            raise SystemExit("ZIP contains missing, extra, or duplicate entries")
        for info in infos:
            if info.is_dir() or info.flag_bits & 0x1:
                raise SystemExit(f"Directory or encrypted ZIP entry is not allowed: {info.filename}")
            relative_name = info.filename.removeprefix(ZIP_ROOT + "/")
            validate_relative_name(relative_name)
            if archive.read(info) != files[relative_name].read_bytes():
                raise SystemExit(f"ZIP content differs from staging: {info.filename}")
        corrupt = archive.testzip()
        if corrupt is not None:
            raise SystemExit(f"ZIP CRC validation failed: {corrupt}")
    digest = sha256_file(ARCHIVE)
    expected_sidecar = f"{digest}  {ARCHIVE.name}\n"
    if ARCHIVE_SHA256.read_text(encoding="ascii") != expected_sidecar:
        raise SystemExit("ZIP SHA256 sidecar mismatch")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--verify", action="store_true",
        help="validate existing staging and ZIP without rebuilding them",
    )
    args = parser.parse_args()
    if not args.verify:
        build_staging()
        files = validate_staging()
        write_archive(files)
    else:
        files = validate_staging()
    validate_archive(files)
    print(f"Staging: {STAGE.relative_to(ROOT).as_posix()} ({len(files)} files)")
    print(f"Release: {ARCHIVE.relative_to(ROOT).as_posix()} ({ARCHIVE.stat().st_size} bytes)")
    print(f"Release SHA256: {sha256_file(ARCHIVE)}")
    print("Allowlist, secret/runtime/build-output exclusions, checksums, ZIP bytes and CRC: OK")


if __name__ == "__main__":
    main()
