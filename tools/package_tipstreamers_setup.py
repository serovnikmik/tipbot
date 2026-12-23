#!/usr/bin/env python3
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys

ROOT = Path(__file__).resolve().parent.parent
VERSION = (ROOT / "VERSION").read_text(encoding="ascii").strip()
PROJECT = ROOT / "src" / "TipBotInstaller" / "TipBotInstaller.csproj"
PAYLOAD = ROOT / "deploy" / "TipBot-friend-release.zip"
RESOURCE = ROOT / "src" / "TipBotInstaller" / "obj" / "payload" / "TipStreamersSetup.payload.zip"
BUILD = ROOT / "src" / "TipBotInstaller" / "bin" / "x64" / "Release" / "net48" / "TipStreamersSetup.exe"
OUTPUT = ROOT / "deploy" / f"TipStreamersSetup-v{VERSION}.exe"


def run(*args: str) -> None:
    env = os.environ.copy()
    env["DOTNET_CLI_HOME"] = str(ROOT / ".dotnet-home")
    env["NUGET_PACKAGES"] = str(ROOT / ".nuget" / "packages")
    env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    subprocess.run(args, cwd=ROOT, env=env, check=True)


def sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main() -> None:
    if not PAYLOAD.is_file():
        raise SystemExit("Build and verify deploy/TipBot-friend-release.zip first")
    RESOURCE.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(PAYLOAD, RESOURCE)
    run("dotnet", "build", str(PROJECT), "-c", "Release", "--nologo", "-p:Platform=x64", "--no-incremental")
    if not BUILD.is_file() or BUILD.stat().st_size <= PAYLOAD.stat().st_size:
        raise SystemExit("Installer does not contain the expected embedded payload")
    shutil.copy2(BUILD, OUTPUT)
    result = subprocess.run([str(OUTPUT), "--verify-payload"], cwd=ROOT, timeout=60, check=False)
    if result.returncode != 0:
        raise SystemExit("Embedded payload verification failed")
    digest = sha256(OUTPUT)
    OUTPUT.with_name(OUTPUT.name + ".sha256").write_text(
        f"{digest}  {OUTPUT.name}\n", encoding="ascii")
    print(f"Installer: {OUTPUT.relative_to(ROOT)}")
    print(f"Payload: {PAYLOAD.stat().st_size} bytes, SHA256 {sha256(PAYLOAD)}")
    print(f"EXE: {OUTPUT.stat().st_size} bytes, SHA256 {digest}")
    print("Embedded payload open/manifest/SB version verification: PASS")


if __name__ == "__main__":
    main()
