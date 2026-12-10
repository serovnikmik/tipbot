#!/usr/bin/env python3
"""Prepare generated host-base copies for diagnostic syntax/fake-host tests."""
from pathlib import Path

root = Path(__file__).resolve().parent.parent
target = root / "tools" / "obj"
target.mkdir(parents=True, exist_ok=True)
needle = "public class CPHInline"

source = root / "streamerbot" / "DirectHelixDiagnosticAction.cs"
text = source.read_text(encoding="utf-8-sig")
if text.count(needle) != 1:
    raise SystemExit("Expected exactly one direct-Helix CPHInline declaration")
(target / "DirectHelixDiagnosticActionSyntax.cs").write_text(
    text.replace(needle, "public class CPHInline_DirectHelixDiagnostic : CPHHostBase", 1),
    encoding="utf-8", newline="\n",
)

source = root / "streamerbot" / "DaRenderingDiagnosticAction.cs"
text = source.read_text(encoding="utf-8-sig")
if text.count(needle) != 1:
    raise SystemExit("Expected exactly one DA diagnostic CPHInline declaration")
prepared = text.replace(needle, "public class CPHInline_DaRenderingDiagnostic : CPHHostBase", 1)
(target / "DaRenderingDiagnosticActionSyntax.cs").write_text(
    prepared, encoding="utf-8", newline="\n",
)
# Only the disposable fake-host copy replaces the real 12-second sleep with a recorder.
if prepared.count("Thread.Sleep(12000);") != 1:
    raise SystemExit("Expected exactly one DA diagnostic 12-second wait")
(target / "DaRenderingDiagnosticActionRegression.cs").write_text(
    prepared.replace("Thread.Sleep(12000);", "CPH.RecordDelay(12000);", 1),
    encoding="utf-8", newline="\n",
)
print("Prepared direct-Helix and DA diagnostic compile-only/fake-host copies; shipped sources unchanged.")
