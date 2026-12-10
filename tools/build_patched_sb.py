#!/usr/bin/env python3
"""Build and structurally verify the patched Streamer.bot v1.1.0 import."""
from __future__ import annotations

import base64
import copy
import gzip
import hashlib
import io
import json
from pathlib import Path

EXPECTED_RELEASE_SHA256 = "78086c76bafe37fc5b66658e6e2f1a91e5fc1016ba1a336783c2082c432fbea9"
EXPECTED_UPSTREAM_MAIN_SHA256 = "057dff20d712d23c72a5e7c587a2ff90ac2cf3ca4bee2c2f53f4e77755047099"
EXPECTED_PATCHED_SOURCE_SHA256 = "d1770eeb735f6eb0ca484aa7c3759879b9c60c509298a49a0ef45af466ff3bd6"
ACTION_NAME = "-- DonationAlerts Code"
CODE_NAME = "DonationAlert Method Collection"

ROOT = Path(__file__).resolve().parent.parent
RELEASE = ROOT / "third_party" / "release-v1.1.0" / "install.sb"
PATCHED_SOURCE = ROOT / "third_party" / "streamer.bot-donationAlerts" / "integration.cs"
OUTPUT = ROOT / "streamerbot" / "install.patched.sb"


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def normalized(text: str) -> str:
    return text.replace("\r\n", "\n").strip()


def decode_sb(data: bytes) -> dict:
    packed = base64.b64decode(data, validate=True)
    if packed[:4] != b"SBAE":
        raise ValueError("Missing SBAE header")
    payload = gzip.decompress(packed[4:])
    result = json.loads(payload.decode("utf-8-sig"))
    if not isinstance(result, dict) or not isinstance(result.get("data"), dict):
        raise ValueError("Unexpected Streamer.bot import root")
    return result


def encode_sb(document: dict) -> bytes:
    # v1.1.0 uses base64(SBAE + gzip(UTF-8 JSON)). No compiled assemblies are added.
    text = json.dumps(document, ensure_ascii=False, indent=2).replace("\n", "\r\n")
    buffer = io.BytesIO()
    with gzip.GzipFile(filename="", mode="wb", fileobj=buffer, compresslevel=9, mtime=0) as stream:
        stream.write(text.encode("utf-8"))
    return base64.b64encode(b"SBAE" + buffer.getvalue())


def find_main_code(document: dict) -> dict:
    actions = [a for a in document["data"]["actions"] if a.get("name") == ACTION_NAME]
    if len(actions) != 1:
        raise ValueError("Expected one main integration Action")
    blocks = [
        s for s in actions[0]["subActions"]
        if s.get("type") == 99999 and s.get("name") == CODE_NAME
    ]
    if len(blocks) != 1:
        raise ValueError("Expected one named main C# block")
    return blocks[0]


def main() -> None:
    release_bytes = RELEASE.read_bytes()
    if sha256(release_bytes) != EXPECTED_RELEASE_SHA256:
        raise SystemExit("Release install.sb SHA256 mismatch; refusing to patch")

    original = decode_sb(release_bytes)
    # Prove that the container parser and writer are structurally lossless before editing.
    if decode_sb(encode_sb(original)) != original:
        raise SystemExit("Unmodified .sb semantic round-trip failed")

    main_code = find_main_code(original)
    upstream_source = base64.b64decode(main_code["byteCode"], validate=True).decode("utf-8-sig")
    if sha256(normalized(upstream_source).encode("utf-8")) != EXPECTED_UPSTREAM_MAIN_SHA256:
        raise SystemExit("Release C# does not match approved v1.1.0 source; refusing to patch")

    patched_source = PATCHED_SOURCE.read_text(encoding="utf-8-sig")
    patched_source_hash = sha256(normalized(patched_source).encode("utf-8"))
    if patched_source_hash != EXPECTED_PATCHED_SOURCE_SHA256:
        raise SystemExit("Patched integration.cs SHA256 mismatch; refusing to build unreviewed source")
    patched = copy.deepcopy(original)
    patched_main = find_main_code(patched)
    patched_main["byteCode"] = base64.b64encode(
        (normalized(patched_source) + "\r\n").encode("utf-8")
    ).decode("ascii")
    patched_main["precompile"] = True

    output_bytes = encode_sb(patched)
    decoded = decode_sb(output_bytes)
    if decoded != patched:
        raise SystemExit("Patched .sb semantic round-trip failed")
    decoded_source = base64.b64decode(
        find_main_code(decoded)["byteCode"], validate=True
    ).decode("utf-8-sig")
    if normalized(decoded_source) != normalized(patched_source):
        raise SystemExit("Patched C# did not survive the .sb round-trip")
    if find_main_code(decoded)["precompile"] is not True:
        raise SystemExit("Precompile was not retained")

    # Every action/command/queue ID and binding must remain exactly as released.
    allowed_action = ACTION_NAME
    for before, after in zip(original["data"]["actions"], decoded["data"]["actions"]):
        if before.get("name") != allowed_action or after.get("name") != allowed_action:
            if before != after:
                raise SystemExit("Unexpected non-main Action mutation")
            continue
        before_copy = copy.deepcopy(before)
        after_copy = copy.deepcopy(after)
        before_block = find_main_code({"data": {"actions": [before_copy]}})
        after_block = find_main_code({"data": {"actions": [after_copy]}})
        before_block["byteCode"] = after_block["byteCode"] = "redacted-for-structural-diff"
        before_block["precompile"] = after_block["precompile"] = True
        if before_copy != after_copy:
            raise SystemExit("Unexpected main Action binding/reference mutation")
    for key in ("commands", "queues", "timers", "websocketClients", "websocketServers"):
        if original["data"][key] != decoded["data"][key]:
            raise SystemExit(f"Unexpected {key} mutation")

    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    OUTPUT.write_bytes(output_bytes)
    # Deterministic writer: rebuilding from identical inputs must be byte-identical.
    if encode_sb(patched) != output_bytes:
        raise SystemExit("Non-deterministic .sb output")
    digest = sha256(output_bytes)
    OUTPUT.with_name(OUTPUT.name + ".sha256").write_bytes(
        (digest + "  install.patched.sb\n").encode("ascii")
    )
    print(f"Release SHA256 verified: {EXPECTED_RELEASE_SHA256}")
    print(f"Patched source SHA256 verified: {patched_source_hash}")
    print(f"Patched import: {OUTPUT.relative_to(ROOT)}")
    print(f"Patched import SHA256: {digest}")
    print("SBAE/base64/gzip/JSON round-trip, C# payload, precompile, IDs and bindings: OK")


if __name__ == "__main__":
    main()
