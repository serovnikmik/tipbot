#!/usr/bin/env python3
"""Prepare an isolated deployed-style runtime and path-adjusted smoke-only adapter copy."""
from pathlib import Path
import shutil

ROOT = Path(__file__).resolve().parent.parent
TOOLS = ROOT / "tools"
WORK = TOOLS / "obj" / "HostLoaderSmoke"
RUNTIME = WORK / "runtime"
RELEASE = ROOT / "src" / "TipBot" / "bin" / "x64" / "Release" / "net48"

if WORK.parent != TOOLS / "obj" or WORK.name != "HostLoaderSmoke":
    raise SystemExit("Refusing to clean an unexpected smoke path")
if WORK.exists():
    shutil.rmtree(WORK)
(RUNTIME / "bin").mkdir(parents=True)
(RUNTIME / "config").mkdir()
for name in ("TipBot.dll", "System.Data.SQLite.dll", "e_sqlite3.dll"):
    shutil.copyfile(RELEASE / name, RUNTIME / "bin" / name)
shutil.copyfile(ROOT / "config" / "settings.json", RUNTIME / "config" / "settings.json")
shutil.copytree(ROOT / "overlay", RUNTIME / "overlay")
shutil.copytree(ROOT / "admin", RUNTIME / "admin")
shutil.copytree(ROOT / "assets", RUNTIME / "assets")

source = (ROOT / "streamerbot" / "TipBotAdapter.cs").read_text(encoding="utf-8-sig")
runtime_line = 'private const string RuntimeRoot = @"C:\\Streamer.bot\\TipBot";'
replacement = 'private const string RuntimeRoot = @"' + str(RUNTIME) + '";'
if source.count(runtime_line) != 1 or source.count("public class CPHInline") != 1:
    raise SystemExit("Unexpected central adapter shape for smoke preparation")
source = source.replace(runtime_line, replacement, 1).replace(
    "public class CPHInline", "public class CPHInline_TipBotAdapterSmoke : CPHHostBase", 1)
(WORK / "TipBotAdapterSmoke.cs").write_text(source, encoding="utf-8", newline="\n")
print("Prepared smoke-only central copy and real net48 DLL/config runtime:", RUNTIME)
