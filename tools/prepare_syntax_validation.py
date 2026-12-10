#!/usr/bin/env python3
"""Prepare compile-only copies with Streamer.bot host base classes injected."""
from pathlib import Path

root = Path(__file__).resolve().parent.parent
target_dir = root / "tools" / "obj"
target_dir.mkdir(parents=True, exist_ok=True)

source = root / "third_party" / "streamer.bot-donationAlerts" / "integration.cs"
text = source.read_text(encoding="utf-8-sig")
needle = "public class CPHInline"
if text.count(needle) != 1:
    raise SystemExit("Expected exactly one CPHInline declaration in DonationAlerts integration")
(target_dir / "IntegrationSyntax.cs").write_text(
    text.replace(needle, "public class CPHInline : CPHHostBase", 1),
    encoding="utf-8",
    newline="\n",
)

adapter_sources = sorted((root / "streamerbot").glob("*.cs"))
if not adapter_sources:
    raise SystemExit("No TipBot adapter sources found")
for adapter in adapter_sources:
    text = adapter.read_text(encoding="utf-8-sig")
    if text.count(needle) != 1:
        raise SystemExit("Expected exactly one CPHInline declaration in " + adapter.name)
    # Host code blocks are separate compilations and may all use CPHInline. Rename only
    # the generated compile-only copies so Roslyn can check all of them in one project.
    class_name = "CPHInline_" + adapter.stem
    prepared = text.replace(needle, "public class " + class_name + " : CPHHostBase", 1)
    (target_dir / (adapter.stem + "Syntax.cs")).write_text(
        prepared, encoding="utf-8", newline="\n"
    )
    print("Prepared compile-only adapter:", adapter.name)

print("Compile-only sources prepared; no credentials or tokens printed.")
