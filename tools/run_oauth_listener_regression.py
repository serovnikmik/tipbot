#!/usr/bin/env python3
"""Build and run the real net48 DonationAlerts loopback listener regression."""
from pathlib import Path
import os
import subprocess
import sys

ROOT = Path(__file__).resolve().parent.parent
TOOLS = ROOT / "tools"
env = os.environ.copy()
env.setdefault("DOTNET_CLI_HOME", str(ROOT / ".dotnet-home"))
env.setdefault("NUGET_PACKAGES", str(ROOT / ".nuget" / "packages"))
env.setdefault("DOTNET_CLI_TELEMETRY_OPTOUT", "1")
subprocess.run([sys.executable, str(TOOLS / "prepare_syntax_validation.py")], cwd=ROOT, check=True)
subprocess.run([
    "dotnet", "build", str(TOOLS / "OAuthListenerRegression.csproj"),
    "-c", "Release", "--nologo",
], cwd=ROOT, env=env, check=True)
executable = TOOLS / "bin" / "OAuthListenerRegression" / "Release" / "net48" / "OAuthListenerRegression.exe"
subprocess.run([str(executable)], cwd=ROOT, env=env, check=True)
