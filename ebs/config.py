"""Environment-based configuration with no secret persistence."""

from __future__ import annotations

import base64
import binascii
import json
import os
from dataclasses import dataclass
from pathlib import Path
from urllib.parse import urlsplit


class ConfigurationError(RuntimeError):
    """Raised when required production configuration is missing or invalid."""


@dataclass(frozen=True)
class Settings:
    extension_secret: str
    channels_file: Path
    request_timeout_seconds: float = 10.0
    result_ttl_seconds: float = 900.0
    extension_origin: str | None = None
    extension_client_id: str | None = None

    @classmethod
    def from_env(cls) -> "Settings":
        secret = os.environ.get("TWITCH_EXTENSION_SECRET", "").strip()
        channels_file = os.environ.get("TIPBOT_CHANNELS_FILE", "").strip()
        if not secret:
            raise ConfigurationError("TWITCH_EXTENSION_SECRET is required")
        if not channels_file:
            raise ConfigurationError("TIPBOT_CHANNELS_FILE is required")

        settings = cls(
            extension_secret=secret,
            channels_file=Path(channels_file),
            request_timeout_seconds=_positive_float(
                "TIP_REQUEST_TIMEOUT_SECONDS", "10"
            ),
            result_ttl_seconds=_positive_float("TIP_RESULT_TTL_SECONDS", "900"),
            extension_origin=_extension_origin(),
            extension_client_id=os.environ.get(
                "TWITCH_EXTENSION_CLIENT_ID", ""
            ).strip()
            or None,
        )
        if settings.extension_origin is None:
            raise ConfigurationError("TWITCH_EXTENSION_ORIGIN is required")
        settings.resolved_extension_client_id()
        # Fail at startup rather than on the first viewer request.
        settings.decoded_extension_secret()
        settings.load_channel_tokens()
        return settings

    def decoded_extension_secret(self) -> bytes:
        try:
            decoded = base64.b64decode(self.extension_secret, validate=True)
        except (binascii.Error, ValueError) as exc:
            raise ConfigurationError(
                "TWITCH_EXTENSION_SECRET must be valid base64"
            ) from exc
        if not decoded:
            raise ConfigurationError("TWITCH_EXTENSION_SECRET must not be empty")
        return decoded

    def resolved_extension_client_id(self) -> str:
        """Derive the Twitch Client ID from the configured extension origin."""
        if self.extension_origin is None:
            raise ConfigurationError("TWITCH_EXTENSION_ORIGIN is required")
        hostname = urlsplit(self.extension_origin).hostname or ""
        suffix = ".ext-twitch.tv"
        if not hostname.endswith(suffix):
            raise ConfigurationError(
                "TWITCH_EXTENSION_ORIGIN must be a Twitch extension origin"
            )
        derived = hostname[: -len(suffix)]
        if (
            not derived
            or "." in derived
            or not derived.isascii()
            or any(character not in "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-" for character in derived)
        ):
            raise ConfigurationError("TWITCH_EXTENSION_ORIGIN has an invalid Client ID")
        if (
            self.extension_client_id is not None
            and self.extension_client_id != derived
        ):
            raise ConfigurationError(
                "TWITCH_EXTENSION_CLIENT_ID must match TWITCH_EXTENSION_ORIGIN"
            )
        return derived

    def load_channel_tokens(self) -> dict[str, str]:
        try:
            with self.channels_file.open("r", encoding="utf-8") as handle:
                document = json.load(handle)
        except (OSError, json.JSONDecodeError) as exc:
            raise ConfigurationError("TIPBOT_CHANNELS_FILE cannot be loaded") from exc

        channels = document.get("channels") if isinstance(document, dict) else None
        if not isinstance(channels, dict):
            raise ConfigurationError("channels file must contain a channels object")

        result: dict[str, str] = {}
        for channel_id, token in channels.items():
            if (
                not isinstance(channel_id, str)
                or not channel_id.isascii()
                or not channel_id.isdigit()
                or not isinstance(token, str)
                or not token
                or not token.isascii()
            ):
                raise ConfigurationError(
                    "channels must map numeric channel IDs to non-empty tokens"
                )
            result[channel_id] = token
        return result


def _extension_origin() -> str | None:
    origin = os.environ.get("TWITCH_EXTENSION_ORIGIN", "").strip().rstrip("/")
    if not origin:
        return None
    if not origin.startswith("https://") or "/" in origin.removeprefix("https://"):
        raise ConfigurationError(
            "TWITCH_EXTENSION_ORIGIN must be an HTTPS origin without a path"
        )
    return origin


def _positive_float(name: str, default: str) -> float:
    raw = os.environ.get(name, default)
    try:
        value = float(raw)
    except ValueError as exc:
        raise ConfigurationError(f"{name} must be a number") from exc
    if not 0 < value <= 3600:
        raise ConfigurationError(f"{name} must be greater than 0 and at most 3600")
    return value
