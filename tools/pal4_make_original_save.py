#!/usr/bin/env python3
"""Create an original PAL4 save slot from a SharpDemo story point.

The original save format is the one decoded by betesla/OpenPAL4
(`GameSaveWriter`/`GameDataSaveSection`): a GBK title, a 0x34-byte header,
then marker + binary-XML sections. This tool does not rewrite the whole
archive; it clones a nearby original save and patches the fields the story
point owns:

  * title and header game_global (progress)
  * GameData: MVar, ElapsedTime, dataInt mapping (port globals -> original
    entries 21..25, 27..68)
  * ARENA: world/area/diff, LeaderPos_X/Y/Z, LeaderRot_Y

Inventory, player equipment and the arena cache remain from the base save.
Choose a base with the same scene/block and a close progress to keep those
consistent. The tool never modifies the base save; --install backs up the
target slot first.

Examples:
  python tools/pal4_make_original_save.py --point bagongshan --slot 90
  python tools/pal4_make_original_save.py --point morning-liufu --slot 90 --dry-run
  python tools/pal4_make_original_save.py --point save-009 --slot 90 --install
  python tools/pal4_make_original_save.py --list-points
  python tools/pal4_make_original_save.py --list-saves

The output defaults to Saved/PAL4OriginalSaves/<slot>.dat + .png. Use
--install to copy into the game's save folder (the source install is never
modified without that flag).
"""
from __future__ import annotations

import argparse
import json
import os
import shutil
import struct
import sys
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
DEFAULT_POINTS = REPO / "Script/Pal4.Core/Resources/StoryPoints.json"
DEFAULT_STEAM = Path(r"E:/Program Files (x86)/Steam/steamapps/common/Chinese Paladin 4")
GBK = "gbk"

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")


# ---------------------------------------------------------------------------
# Small binary helpers (same attribute layout as Pal4SaveFile.TryFindField)

def find_field(data: bytes, name: str, start: int = 0) -> tuple[int, int, int] | None:
    """Return (type, name_offset, value_offset) for [u32 type][u32 len][name][value]."""
    needle = name.encode("ascii")
    offset = start
    while True:
        found = data.find(needle, offset)
        if found < 0:
            return None
        if found >= 8 and struct.unpack_from("<i", data, found - 4)[0] == len(needle):
            field_type = struct.unpack_from("<I", data, found - 8)[0]
            if field_type in (1, 2, 3):
                return field_type, found, found + len(needle)
        offset = found + 1


def read_int(data: bytes, name: str, start: int = 0) -> int | None:
    field = find_field(data, name, start)
    if field is None or field[0] != 1 or field[2] + 4 > len(data):
        return None
    return struct.unpack_from("<i", data, field[2])[0]


def read_float(data: bytes, name: str, start: int = 0) -> float | None:
    field = find_field(data, name, start)
    if field is None or field[0] != 2 or field[2] + 4 > len(data):
        return None
    return struct.unpack_from("<f", data, field[2])[0]


def read_string(data: bytes, name: str, start: int = 0) -> str | None:
    field = find_field(data, name, start)
    if field is None or field[0] != 3 or field[2] + 4 > len(data):
        return None
    length = struct.unpack_from("<i", data, field[2])[0]
    if length < 0 or field[2] + 4 + length > len(data):
        return None
    return data[field[2] + 4:field[2] + 4 + length].decode(GBK, errors="replace")


def write_int(data: bytearray, name: str, value: int, start: int = 0) -> bool:
    field = find_field(bytes(data), name, start)
    if field is None or field[0] != 1 or field[2] + 4 > len(data):
        return False
    struct.pack_into("<I", data, field[2], int(value) & 0xFFFFFFFF)
    return True


def write_float(data: bytearray, name: str, value: float, start: int = 0) -> bool:
    field = find_field(bytes(data), name, start)
    if field is None or field[0] != 2 or field[2] + 4 > len(data):
        return False
    struct.pack_into("<f", data, field[2], float(value))
    return True


def write_string_same_length(data: bytearray, name: str, value: str, start: int = 0) -> bool:
    """Patch a length-prefixed GBK string only when its byte length is unchanged."""
    field = find_field(bytes(data), name, start)
    if field is None or field[0] != 3 or field[2] + 4 > len(data):
        return False
    old_length = struct.unpack_from("<i", data, field[2])[0]
    encoded = value.encode(GBK)
    if len(encoded) != old_length or field[2] + 4 + old_length > len(data):
        return False
    data[field[2] + 4:field[2] + 4 + old_length] = encoded
    return True


# ---------------------------------------------------------------------------
# Original save slot parsing

@dataclass
class SaveInfo:
    index: int
    path: Path
    title: str
    progress: int
    world: str
    area: str
    diff: str
    position: tuple[float, float, float]
    angle: float | None
    data: bytes

    @property
    def block(self) -> str:
        return self.area or self.diff

    @property
    def data_block(self) -> str:
        return self.diff or self.area


def read_save(path: Path, index: int) -> SaveInfo | None:
    data = path.read_bytes()
    if len(data) < 64:
        return None
    title_length = struct.unpack_from("<i", data, 0)[0]
    if title_length <= 0 or 4 + title_length + 0x34 > len(data):
        return None
    title = data[4:4 + title_length].decode(GBK, errors="replace").strip()
    progress = struct.unpack_from("<i", data, 4 + title_length + 0x24)[0]
    world = read_string(data, "world") or ""
    area = read_string(data, "area") or ""
    diff = read_string(data, "diff") or ""
    if not world:
        return None
    return SaveInfo(
        index=index,
        path=path,
        title=title,
        progress=progress,
        world=world,
        area=area,
        diff=diff,
        position=(
            read_float(data, "LeaderPos_X") or 0.0,
            read_float(data, "LeaderPos_Y") or 0.0,
            read_float(data, "LeaderPos_Z") or 0.0,
        ),
        angle=read_float(data, "LeaderRot_Y"),
        data=data,
    )


def find_save_directory(data_root: Path) -> Path:
    root = data_root.resolve()
    if root.name.lower() == "save":
        return root
    if root.name.lower() == "gamedata":
        return root.parent / "save"
    if (root / "gamedata").is_dir():
        return root / "save"
    if (root / "save").is_dir():
        return root / "save"
    return root.parent / "save"


def load_saves(save_dir: Path) -> list[SaveInfo]:
    saves: list[SaveInfo] = []
    if not save_dir.is_dir():
        return saves
    for path in sorted(save_dir.glob("*.dat")):
        if not path.stem.isdigit():
            continue
        try:
            info = read_save(path, int(path.stem))
        except (OSError, ValueError, struct.error):
            continue
        if info is not None:
            saves.append(info)
    saves.sort(key=lambda item: item.index)
    return saves


# ---------------------------------------------------------------------------
# Story point loading

def load_points(path: Path) -> list[dict]:
    document = json.loads(path.read_text(encoding="utf-8"))
    return document["points"]


def find_point(points: list[dict], key: str) -> dict | None:
    for point in points:
        if str(point.get("id", "")).lower() == key.lower():
            return point
        for alias in point.get("aliases") or []:
            if str(alias).lower() == key.lower():
                return point
    return None


def point_position(point: dict) -> tuple[float, float, float] | None:
    snapshot = point.get("snapshot") or {}
    position = snapshot.get("position") or {}
    for source in (point, position):
        x, y, z = source.get("x"), source.get("y"), source.get("z")
        if all(isinstance(v, (int, float)) for v in (x, y, z)):
            return float(x), float(y), float(z)
    return None


def point_angle(point: dict) -> float | None:
    for source in (point, point.get("snapshot") or {}):
        value = source.get("angle")
        if isinstance(value, (int, float)):
            return float(value)
    return None


def point_globals(point: dict) -> list[int] | None:
    snapshot = point.get("snapshot") or {}
    values = snapshot.get("globals")
    if isinstance(values, list) and values:
        return [int(v) & 0xFFFFFFFF for v in values]
    return None


def truncate_gbk(text: str, max_bytes: int = 60) -> str:
    encoded = text.encode(GBK, errors="replace")
    if len(encoded) <= max_bytes:
        return text
    # Cut at a character boundary.
    out = []
    used = 0
    for char in text:
        chunk = char.encode(GBK, errors="replace")
        if used + len(chunk) > max_bytes:
            break
        out.append(char)
        used += len(chunk)
    return "".join(out)


# ---------------------------------------------------------------------------
# Base save selection

def choose_base(point: dict, saves: list[SaveInfo], explicit: int | None) -> SaveInfo:
    if explicit is not None:
        for save in saves:
            if save.index == explicit:
                return save
        raise SystemExit(f"base slot {explicit} is not a readable original save")

    point_id = str(point.get("id", ""))
    if point_id.lower().startswith("save-") and point_id[5:].isdigit():
        wanted = int(point_id[5:])
        for save in saves:
            if save.index == wanted:
                return save

    scene = str(point["scene"])
    block = str(point["block"])
    data_block = str(point.get("dataBlock") or block)
    progress = int(point.get("progress") or 0)

    def rank(save: SaveInfo) -> tuple[int, int, float]:
        exact = save.world == scene and save.area == block and save.diff == data_block
        same_block = save.world == scene and save.block == block
        same_scene = save.world == scene
        tier = 0 if exact else 1 if same_block else 2 if same_scene else 3
        return tier, abs(save.progress - progress), 0.0

    candidates = [save for save in saves if save.world == scene]
    if not candidates:
        available = sorted({f"{s.world}/{s.block}" for s in saves})
        raise SystemExit(
            f"no original save for scene {scene}/{block}; available: {', '.join(available[:20])}\n"
            "Use --base <slot> to force a base save.")
    candidates.sort(key=rank)
    return candidates[0]


# ---------------------------------------------------------------------------
# Save generation

def build_save(point: dict, base: SaveInfo, title: str, slot: int,
               keep_area: bool = False) -> tuple[bytes, list[str]]:
    notes: list[str] = []
    data = bytearray(base.data)
    scene = str(point["scene"])
    block = str(point["block"])
    data_block = str(point.get("dataBlock") or block)
    progress = int(point.get("progress") or 0)

    # Rebuild the prefix because the title length may differ. The 0x34-byte
    # header (including game_global at +0x24) is copied from the base.
    old_title_length = struct.unpack_from("<i", data, 0)[0]
    header = bytearray(data[4 + old_title_length:4 + old_title_length + 0x34])
    struct.pack_into("<I", header, 0x24, progress & 0xFFFFFFFF)
    encoded_title = title.encode(GBK)
    if len(encoded_title) > 0x7FFFFFFF:
        raise SystemExit("title is too long")
    new_data = bytearray(struct.pack("<i", len(encoded_title)) + encoded_title + header)
    new_data.extend(data[4 + old_title_length + 0x34:])
    data = new_data

    # GameData section: MVar/ElapsedTime/dataInt. These are all int attributes;
    # the XML length stays unchanged, so in-place patching is safe.
    if not write_int(data, "MVar", progress):
        notes.append("warning: MVar field not found")
    snapshot = point.get("snapshot") or {}
    play_seconds = snapshot.get("playSeconds")
    if isinstance(play_seconds, (int, float)) and play_seconds >= 0:
        if not write_int(data, "ElapsedTime", int(play_seconds)):
            notes.append("warning: ElapsedTime field not found")

    globals_values = point_globals(point)
    if globals_values is not None:
        # Port globals 0..47 -> original MVar + dataInt21..25,27..68.
        entries = list(range(21, 26)) + list(range(27, 69))
        for global_index in range(1, min(48, len(globals_values))):
            entry = entries[global_index - 1]
            if not write_int(data, f"dataInt{entry}", globals_values[global_index]):
                notes.append(f"warning: dataInt{entry} field not found")
    else:
        notes.append("note: point has no snapshot globals; GameData flags come from the base save")

    # ARENA section: scene strings must keep their GBK length; the base
    # chooser prefers an exact scene/block, so normally only position/angle
    # change. If a string length differs, fail instead of corrupting offsets.
    arena_start = data.find(b"ARENA_SERIALIZE_FLAG")
    search_start = max(0, arena_start - 8)
    for name, value in (("world", scene), ("area", block), ("diff", data_block)):
        old = read_string(data, name, search_start)
        if old is None:
            notes.append(f"warning: {name} field not found")
            continue
        if old == value:
            continue
        if keep_area and name in ("area", "diff"):
            notes.append(f"kept base {name}: '{old}' (port block '{value}' has no original slot)")
            continue
        if not write_string_same_length(data, name, value, search_start):
            raise SystemExit(
                f"cannot patch {name}: '{old}' -> '{value}' changes GBK length; "
                "choose a base save with the same scene/block (--base) or generate "
                "the save from a scanned save at that scene.")
        notes.append(f"patched {name}: {old} -> {value}")

    position = point_position(point)
    if position is not None:
        for name, value in zip(("LeaderPos_X", "LeaderPos_Y", "LeaderPos_Z"), position):
            if not write_float(data, name, value):
                notes.append(f"warning: {name} field not found")
    else:
        notes.append("note: point has no position; keeping base LeaderPos")

    angle = point_angle(point)
    if angle is not None:
        if not write_float(data, "LeaderRot_Y", angle):
            notes.append("warning: LeaderRot_Y field not found")

    return bytes(data), notes


def validate_generated(path: Path, slot: int, point: dict) -> list[str]:
    info = read_save(path, slot)
    if info is None:
        return ["validation failed: generated save is not readable"]
    lines = [
        f"slot={slot} title={info.title} progress={info.progress} "
        f"scene={info.world}/{info.block} data={info.diff} "
        f"pos=({info.position[0]:.3f},{info.position[1]:.3f},{info.position[2]:.3f}) "
        f"angle={info.angle}",
    ]
    expected_progress = int(point.get("progress") or 0)
    if info.progress != expected_progress:
        lines.append(f"validation warning: progress {info.progress} != {expected_progress}")
    return lines


# ---------------------------------------------------------------------------
# CLI

def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description="Create an original PAL4 save from a story point")
    parser.add_argument("--data", type=Path, default=Path(os.environ.get("PAL4_DATA_PATH", DEFAULT_STEAM)),
                        help="PAL4 install root, gamedata folder or save folder")
    parser.add_argument("--points", type=Path, default=DEFAULT_POINTS, help="StoryPoints.json")
    parser.add_argument("--point", help="story point id (e.g. bagongshan, save-009)")
    parser.add_argument("--slot", type=int, default=90, help="output slot (default 90)")
    parser.add_argument("--base", type=int, help="force a base original save slot")
    parser.add_argument("--keep-area", action="store_true",
                        help="keep the base area/diff when the port block has no original slot")
    parser.add_argument("--title", help="save title (default: point label)")
    parser.add_argument("--out", type=Path, help="output directory (default Saved/PAL4OriginalSaves)")
    parser.add_argument("--install", action="store_true", help="write into the game save folder (backs up target)")
    parser.add_argument("--dry-run", action="store_true", help="print the patch plan without writing")
    parser.add_argument("--list-points", action="store_true")
    parser.add_argument("--list-saves", action="store_true")
    args = parser.parse_args(argv)

    save_dir = find_save_directory(args.data)
    saves = load_saves(save_dir)
    points = load_points(args.points)

    if args.list_saves:
        print(f"# {len(saves)} readable saves in {save_dir}")
        for save in saves:
            print(f"{save.index:3d} {save.title} {save.world}/{save.block} progress={save.progress} "
                  f"pos=({save.position[0]:.1f},{save.position[1]:.1f},{save.position[2]:.1f})")
        return 0

    if args.list_points:
        print(f"# {len(points)} story points from {args.points}")
        for point in points:
            snapshot = " snapshot" if point.get("snapshot") else ""
            print(f"{point['id']:<32} {point['scene']}/{point['block']} progress={point['progress']} "
                  f"{point['label']}{snapshot}")
        return 0

    if not args.point:
        parser.error("--point is required (or use --list-points/--list-saves)")
    point = find_point(points, args.point)
    if point is None:
        raise SystemExit(f"story point '{args.point}' not found")
    # The original load window exposes 100 slots (0..99); higher numbers are
    # accepted for staging catalogues that are copied into 0..99 in batches.
    if not 0 <= args.slot <= 999:
        raise SystemExit("--slot must be 0..999")
    if args.slot < 10 and not args.install:
        print(f"note: slot {args.slot} is a normal user slot; output stays in {args.out or 'Saved/PAL4OriginalSaves'}")

    base = choose_base(point, saves, args.base)
    title = truncate_gbk(args.title or str(point.get("label") or point["id"]))
    payload, notes = build_save(point, base, title, args.slot, keep_area=args.keep_area)

    print(f"point: {point['id']} {point['label']} {point['scene']}/{point['block']} progress={point['progress']}")
    print(f"base : slot {base.index} {base.title} {base.world}/{base.block} progress={base.progress}")
    print(f"title: {title}")
    for note in notes:
        print(" ", note)

    if args.dry_run:
        print("dry-run: no files written")
        return 0

    if args.install:
        target_dir = save_dir
        backup_dir = save_dir / "_pal4make_backup"
        backup_dir.mkdir(exist_ok=True)
        stamp = datetime.now().strftime("%Y%m%d-%H%M%S")
        for suffix in (".dat", ".png"):
            target = save_dir / f"{args.slot}{suffix}"
            if target.exists():
                shutil.copy2(target, backup_dir / f"{args.slot}-{stamp}{suffix}")
                print(f"backup: {target} -> {backup_dir / (f'{args.slot}-{stamp}{suffix}')}")
    else:
        target_dir = args.out or (REPO / "Saved/PAL4OriginalSaves")
        target_dir.mkdir(parents=True, exist_ok=True)

    target = target_dir / f"{args.slot}.dat"
    target.write_bytes(payload)
    thumbnail = base.path.with_suffix(".png")
    if thumbnail.exists():
        shutil.copy2(thumbnail, target_dir / f"{args.slot}.png")
    print(f"written: {target}")
    for line in validate_generated(target, args.slot, point):
        print(" ", line)
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main(sys.argv[1:]))
    except BrokenPipeError:
        raise SystemExit(0)
