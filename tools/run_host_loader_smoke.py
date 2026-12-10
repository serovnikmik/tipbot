#!/usr/bin/env python3
"""Build and execute the net48 separate-AppDomain central host-loader smoke test."""
from pathlib import Path
import os
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from build_patched_sb import decode_sb
from native_chat_schema import RESPONSE_ACTIONS, native_chat_response, native_response_guard

ROOT = Path(__file__).resolve().parent.parent
TOOLS = ROOT / "tools"
import_path = ROOT / "streamerbot" / "tipbot.sb"
document = decode_sb(import_path.read_bytes())
for action in document["data"]["actions"]:
    native = [s for s in action["subActions"] if s.get("type") == 10]
    if action["name"] in RESPONSE_ACTIONS:
        assert action["subActions"][1:] == [
            native_response_guard(action["name"]), native_chat_response(action["name"])]
        assert len(native) == 1 and native[0]["text"] == "%tipBotResponse%"
        assert native[0]["useBot"] is True and native[0]["fallback"] is False
        assert native[0]["pin"] is False and native[0]["pinToStreamEnd"] is False
    else:
        assert not native, "Unexpected native response on " + action["name"]
print("Host smoke import check: three exact type-10 native responses and empty-message guards: OK")
subprocess.run([sys.executable, str(TOOLS / "prepare_host_loader_smoke.py")], cwd=ROOT, check=True)
env = os.environ.copy()
env.setdefault("DOTNET_CLI_HOME", str(ROOT / ".dotnet-home"))
env.setdefault("NUGET_PACKAGES", str(ROOT / ".nuget" / "packages"))
env.setdefault("DOTNET_CLI_TELEMETRY_OPTOUT", "1")
subprocess.run([
    "dotnet", "build", str(TOOLS / "HostLoaderSmoke.csproj"), "-c", "Release",
    "--nologo", "-p:Platform=x64",
], cwd=ROOT, env=env, check=True)
executable = TOOLS / "bin" / "HostLoaderSmoke" / "x64" / "Release" / "net48" / "HostLoaderSmoke.exe"
runtime = TOOLS / "obj" / "HostLoaderSmoke" / "runtime"
subprocess.run([str(executable), str(runtime)], cwd=ROOT, env=env, check=True)
