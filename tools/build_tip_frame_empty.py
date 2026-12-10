#!/usr/bin/env python3
"""Clear the two portrait/name regions while preserving the original Tip frame."""
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
SOURCE = ROOT / "assets" / "tip-frame.png"
DESTINATION = ROOT / "assets" / "tip-frame-empty.png"

# Outer portrait borders in the 620x192 source. The border is redrawn after clearing.
PORTRAITS = ((16, 15, 223, 133), (397, 15, 604, 133))
# Original nicknames occupy these strips below the portraits.
NAMES = ((15, 140, 224, 182), (396, 140, 605, 182))
# Clean background columns on every row; TIPPED and the shard count are excluded.
BACKGROUND_COLUMNS = ((4, 13), (228, 246), (374, 392), (608, 617))


def main():
    image = Image.open(SOURCE).convert("RGB")
    if image.size != (620, 192):
        raise ValueError(f"Unexpected source dimensions: {image.size}")
    pixels = np.asarray(image, dtype=np.float64)
    result = pixels.copy()

    # Estimate the original dark background independently on each row. A linear
    # horizontal gradient retains the source shading without smearing portraits/text.
    sample_x = np.concatenate([np.arange(start, end + 1) for start, end in BACKGROUND_COLUMNS])
    for y in range(image.height):
        sample_y = pixels[y, sample_x, :]
        design = np.column_stack((sample_x, np.ones(sample_x.size)))
        coefficients, _, _, _ = np.linalg.lstsq(design, sample_y, rcond=None)
        all_x = np.arange(image.width)
        result[y, :, :] = np.column_stack((all_x, np.ones(all_x.size))) @ coefficients

    output = Image.fromarray(np.uint8(np.clip(np.rint(result), 0, 255)), "RGB")
    # Restore every pixel outside the intended masks exactly as it was.
    mask = Image.new("L", image.size, 0)
    mask_draw = ImageDraw.Draw(mask)
    for box in PORTRAITS + NAMES:
        mask_draw.rectangle(box, fill=255)
    output = Image.composite(output, image, mask)

    draw = ImageDraw.Draw(output)
    for box in PORTRAITS:
        draw.rectangle(box, outline=(3, 7, 9), width=1)
    output.save(DESTINATION, optimize=True)
    print(f"Wrote {DESTINATION} ({image.width}x{image.height})")
    print("Portrait centers: (119.5, 74), (500.5, 74); name centers: (119.5, 155), (500.5, 155)")


if __name__ == "__main__":
    main()
