"""Validated, immutable extension-button layout state."""

from __future__ import annotations

import math
from dataclasses import dataclass
from typing import Any

MAX_SAFE_INTEGER = 2**53 - 1
_LAYOUT_FIELDS = frozenset({"type", "x", "y", "width", "height", "revision"})


@dataclass(frozen=True)
class Layout:
    x: float
    y: float
    width: float
    height: float
    revision: int

    def as_dict(self) -> dict[str, str | float | int]:
        return {
            "type": "layout",
            "x": self.x,
            "y": self.y,
            "width": self.width,
            "height": self.height,
            "revision": self.revision,
        }


DEFAULT_LAYOUT = Layout(
    x=40 / 1920,
    y=6 / 1080,
    width=112 / 1920,
    height=50 / 1080,
    revision=0,
)


def parse_layout(message: Any) -> Layout | None:
    """Return a canonical layout only for the exact local-WSS contract."""
    if not isinstance(message, dict) or set(message) != _LAYOUT_FIELDS:
        return None
    if message.get("type") != "layout":
        return None

    coordinates: dict[str, float] = {}
    for field in ("x", "y", "width", "height"):
        value = message.get(field)
        if isinstance(value, bool) or not isinstance(value, (int, float)):
            return None
        try:
            number = float(value)
        except (OverflowError, ValueError):
            return None
        if not math.isfinite(number):
            return None
        coordinates[field] = 0.0 if number == 0 else number

    revision = message.get("revision")
    if (
        isinstance(revision, bool)
        or not isinstance(revision, int)
        or not 1 <= revision <= MAX_SAFE_INTEGER
    ):
        return None

    x = coordinates["x"]
    y = coordinates["y"]
    width = coordinates["width"]
    height = coordinates["height"]
    if not 0 <= x <= 1 or not 0 <= y <= 1:
        return None
    if not 0 < width <= 1 or not 0 < height <= 1:
        return None
    if x + width > 1 or y + height > 1:
        return None

    return Layout(x=x, y=y, width=width, height=height, revision=revision)
