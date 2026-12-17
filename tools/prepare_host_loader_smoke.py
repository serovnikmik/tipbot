#!/usr/bin/env python3
"""Prepare an isolated deployed-style runtime and path-adjusted smoke-only adapter copy."""
from pathlib import Path
import shutil

ROOT = Path(__file__).resolve().parent.parent
TOOLS = ROOT / "tools"
WORK = TOOLS / "obj" / "HostLoaderSmoke"
APP_ROOT = WORK / "runtime"
RUNTIME = APP_ROOT / "TipBot"
RELEASE = ROOT / "src" / "TipBot" / "bin" / "x64" / "Release" / "net48"

if WORK.parent != TOOLS / "obj" or WORK.name != "HostLoaderSmoke":
    raise SystemExit("Refusing to clean an unexpected smoke path")
if WORK.exists():
    shutil.rmtree(WORK)
(RUNTIME / "bin").mkdir(parents=True)
(RUNTIME / "config").mkdir()
for name in (
    "TipBot.dll", "System.Data.SQLite.dll", "e_sqlite3.dll",
    "System.Net.WebSockets.Client.dll", "System.Net.WebSockets.dll", "System.Runtime.Serialization.dll",
    "System.Runtime.Serialization.Formatters.dll", "System.Runtime.Serialization.Json.dll",
    "System.Runtime.Serialization.Primitives.dll", "System.Runtime.Serialization.Xml.dll",
):
    shutil.copyfile(RELEASE / name, RUNTIME / "bin" / name)
shutil.copyfile(ROOT / "config" / "settings.json", RUNTIME / "config" / "settings.json")
shutil.copyfile(ROOT / "config" / "extension.local.example.json",
                RUNTIME / "config" / "extension.local.example.json")
shutil.copytree(ROOT / "overlay", RUNTIME / "overlay")
shutil.copytree(ROOT / "admin", RUNTIME / "admin")
shutil.copytree(ROOT / "marker", RUNTIME / "marker")
shutil.copytree(ROOT / "assets", RUNTIME / "assets")
assert (RUNTIME / "assets" / "tip-button-inactive-112x50.png").read_bytes() == (
    ROOT / "extension" / "assets" / "tip-button-inactive-112x50.png").read_bytes()

source = (ROOT / "streamerbot" / "TipBotAdapter.cs").read_text(encoding="utf-8-sig")
app_root_line = "private static readonly string AppRoot = ResolveAppRoot();"
replacement = 'private static readonly string AppRoot = @"' + str(APP_ROOT) + '";'
if source.count(app_root_line) != 1 or source.count("public class CPHInline") != 1:
    raise SystemExit("Unexpected central adapter shape for smoke preparation")
source = source.replace(app_root_line, replacement, 1).replace(
    "public class CPHInline", "public class CPHInline_TipBotAdapterSmoke : CPHHostBase", 1)
(WORK / "TipBotAdapterSmoke.cs").write_text(source, encoding="utf-8", newline="\n")
print("Prepared smoke-only central copy and real net48 DLL/config runtime:", RUNTIME)
print("Smoke AppRoot:", APP_ROOT)
