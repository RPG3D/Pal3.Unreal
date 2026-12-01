#!/usr/bin/env python3
"""Derive a text-free PAL4 story-point button from the original 旧的回忆 atlas.

The original menu buttons have their labels baked into biaoti20.png. This tool
crops the three 旧的回忆 state images, detects the label mask on the green
normal state, fills it with a harmonic (Laplace) interpolation of the oval
fill, and writes 132x55 RGBA PNGs that the frontend loads as button state
textures. normal/hover/pressed share one mask so their shapes stay identical.
"""
from __future__ import annotations

import argparse
import struct
import zlib
from pathlib import Path

BUTTONS = {
    "normal": (892, 516),
    "hover": (0, 530),
    "pressed": (132, 553),
}
WIDTH, HEIGHT = 132, 55


def read_png(path: Path) -> tuple[int, int, list[bytearray]]:
    data = path.read_bytes()
    assert data[:8] == b"\x89PNG\r\n\x1a\n", path
    pos = 8
    idat = bytearray()
    width = height = 0
    while pos < len(data):
        length, kind = struct.unpack(">I4s", data[pos:pos + 8])
        body = data[pos + 8:pos + 8 + length]
        pos += 12 + length
        if kind == b"IHDR":
            width, height, depth, color, _, _, interlace = struct.unpack(">IIBBBBB", body)
            assert (depth, color, interlace) == (8, 6, 0), (depth, color, interlace)
        elif kind == b"IDAT":
            idat += body
        elif kind == b"IEND":
            break
    raw = zlib.decompress(bytes(idat))
    stride = width * 4
    rows: list[bytearray] = []
    prev = bytearray(stride)
    for y in range(height):
        start = y * (stride + 1)
        kind = raw[start]
        line = bytearray(raw[start + 1:start + 1 + stride])
        for x in range(stride):
            left = line[x - 4] if x >= 4 else 0
            up = prev[x]
            upleft = prev[x - 4] if x >= 4 else 0
            if kind == 1:
                line[x] = (line[x] + left) & 0xFF
            elif kind == 2:
                line[x] = (line[x] + up) & 0xFF
            elif kind == 3:
                line[x] = (line[x] + ((left + up) >> 1)) & 0xFF
            elif kind == 4:
                p = left + up - upleft
                pa, pb, pc = abs(p - left), abs(p - up), abs(p - upleft)
                pred = left if pa <= pb and pa <= pc else up if pb <= pc else upleft
                line[x] = (line[x] + pred) & 0xFF
        rows.append(line)
        prev = line
    return width, height, rows


def write_png(path: Path, width: int, height: int, rows: list[bytearray]) -> None:
    def chunk(kind: bytes, body: bytes) -> bytes:
        return (struct.pack(">I", len(body)) + kind + body
                + struct.pack(">I", zlib.crc32(kind + body) & 0xFFFFFFFF))

    raw = b"".join(b"\x00" + bytes(row) for row in rows)
    blob = (b"\x89PNG\r\n\x1a\n"
            + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw, 9))
            + chunk(b"IEND", b""))
    path.write_bytes(blob)


def crop(rows: list[bytearray], x: int, y: int, w: int, h: int) -> list[bytearray]:
    return [bytearray(row[x * 4:(x + w) * 4]) for row in rows[y:y + h]]


def preview(rows: list[bytearray], scale: int = 4) -> list[bytearray]:
    out = []
    for row in rows:
        expanded = bytearray()
        for x in range(len(row) // 4):
            expanded += row[x * 4:x * 4 + 4] * scale
        out.extend(bytearray(expanded) for _ in range(scale))
    return out


def build_label_mask(rows: list[bytearray]) -> list[list[bool]]:
    """Mask the baked label on the green (normal) state.

    Cream text has R >= G > B with R-B > 15; the green oval always has G > R.
    The dark outline is near black. Both are restricted to the eroded interior
    so the oval's rim is not touched, then dilated to cover antialiasing.
    """
    width, height = len(rows[0]) // 4, len(rows)
    interior = [[rows[y][x * 4 + 3] > 128 for x in range(width)] for y in range(height)]
    # Erode the interior so the mask never reaches the dark oval rim.
    for _ in range(4):
        eroded = [[False] * width for _ in range(height)]
        for y in range(1, height - 1):
            for x in range(1, width - 1):
                eroded[y][x] = (interior[y][x] and interior[y - 1][x]
                                and interior[y + 1][x] and interior[y][x - 1]
                                and interior[y][x + 1])
        interior = eroded

    mask = [[False] * width for _ in range(height)]
    found = False
    for y in range(height):
        for x in range(width):
            if not interior[y][x]:
                continue
            r, g, b, a = rows[y][x * 4:x * 4 + 4]
            cream = r >= g >= b and r - b > 15 and r > 150
            dark = max(r, g, b) < 130
            if cream or dark:
                found = True
                for dy in range(-3, 4):
                    for dx in range(-3, 4):
                        yy, xx = y + dy, x + dx
                        if 0 <= yy < height and 0 <= xx < width:
                            mask[yy][xx] = True
    if not found:
        raise SystemExit("label pixels not found")
    return mask


def erase_label(rows: list[bytearray], mask: list[list[bool]]) -> None:
    """Fill the label with a harmonic (Laplace) interpolation.

    Solving Laplace's equation inside the text mask makes the patch flow
    smoothly from the surrounding oval fill in every direction, so no
    column-wise streaks or row-wise bands appear. The mask is shared by all
    three states, keeping normal/hover/pressed identical in shape.
    """
    width, height = len(rows[0]) // 4, len(rows)
    inside = [(x, y) for y in range(height) for x in range(width)
              if mask[y][x] and rows[y][x * 4 + 3] > 128]

    # Seed from the nearest unmasked fill in all four directions so the
    # relaxation starts from the oval's shading instead of the old glyphs.
    for x, y in inside:
        acc = [0, 0, 0]
        count = 0
        for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)):
            xx, yy = x + dx, y + dy
            while 0 <= xx < width and 0 <= yy < height and rows[yy][xx * 4 + 3] > 128:
                if not mask[yy][xx]:
                    for c in range(3):
                        acc[c] += rows[yy][xx * 4 + c]
                    count += 1
                    break
                xx += dx
                yy += dy
        if count:
            for c in range(3):
                rows[y][x * 4 + c] = acc[c] // count

    for _ in range(600):
        change = 0
        for x, y in inside:
            acc = [0, 0, 0]
            count = 0
            for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)):
                xx, yy = x + dx, y + dy
                if 0 <= xx < width and 0 <= yy < height and rows[yy][xx * 4 + 3] > 128:
                    for c in range(3):
                        acc[c] += rows[yy][xx * 4 + c]
                    count += 1
            if count == 0:
                continue
            for c in range(3):
                value = acc[c] // count
                change = max(change, abs(value - rows[y][x * 4 + c]))
                rows[y][x * 4 + c] = value
        if change <= 1:
            break


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--atlas", default="Saved/Review/Pal4Ui/biaoti20.png")
    parser.add_argument("--out", default="Script/Pal4.Frontend/Layouts")
    parser.add_argument("--preview", default="Saved/Review/Pal4Ui")
    args = parser.parse_args()

    _, _, atlas = read_png(Path(args.atlas))
    out = Path(args.out)
    out.mkdir(parents=True, exist_ok=True)
    previews = Path(args.preview)
    previews.mkdir(parents=True, exist_ok=True)

    # All three states share the same label geometry; derive the mask from the
    # green normal state where the cream text is unambiguous.
    mask = build_label_mask(crop(atlas, *BUTTONS["normal"], WIDTH, HEIGHT))
    for name, (x, y) in BUTTONS.items():
        rows = crop(atlas, x, y, WIDTH, HEIGHT)
        write_png(previews / f"Pal4StoryButton-{name}-raw.png", WIDTH * 4, HEIGHT * 4,
                  preview(rows))
        erase_label(rows, mask)
        write_png(out / f"Pal4StoryButton{name}.png", WIDTH, HEIGHT, rows)
        write_png(previews / f"Pal4StoryButton-{name}.png", WIDTH * 4, HEIGHT * 4,
                  preview(rows))
        print("wrote", out / f"Pal4StoryButton{name}.png")


if __name__ == "__main__":
    main()
