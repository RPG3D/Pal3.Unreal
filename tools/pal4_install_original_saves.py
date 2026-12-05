"""Install generated PAL4 story-point saves into the original game's save folder.

The generator (pal4_make_original_save.py) stages one .dat per story point in
Saved/PAL4OriginalSavesAll keyed by 10+point index. The original load window
only exposes slots 0..99, so this tool maps a contiguous slice of story points
onto a slot range and can swap batches later.

Examples:
  python tools/pal4_install_original_saves.py --dry-run
  python tools/pal4_install_original_saves.py --count 100 --start-slot 0
  python tools/pal4_install_original_saves.py --from-point 100 --count 43 --start-slot 0
"""
from __future__ import annotations

import argparse
import json
import shutil
import sys
from datetime import datetime
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
DEFAULT_POINTS = REPO / "Script/Pal4.Core/Resources/StoryPoints.json"
DEFAULT_CATALOG = REPO / "Saved/PAL4OriginalSavesAll"
DEFAULT_STEAM = Path(r"E:/Program Files (x86)/Steam/steamapps/common/Chinese Paladin 4")

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")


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
    return root / "save"


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--data", type=Path, default=Path(DEFAULT_STEAM),
                        help="original game directory (contains gamedata/)")
    parser.add_argument("--catalog", type=Path, default=DEFAULT_CATALOG)
    parser.add_argument("--from-point", type=int, default=0, help="first story point index")
    parser.add_argument("--count", type=int, default=100, help="number of points to install")
    parser.add_argument("--start-slot", type=int, default=0, help="first target slot (0..99)")
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args(argv)

    document = json.loads(DEFAULT_POINTS.read_text(encoding="utf-8"))
    points = document["points"]
    available = []
    for index, point in enumerate(points):
        catalog_slot = 10 + index
        dat = args.catalog / f"{catalog_slot}.dat"
        if dat.exists():
            available.append((index, catalog_slot, point, dat))

    if not 0 <= args.start_slot <= 99:
        raise SystemExit("--start-slot must be 0..99")
    if args.count <= 0 or args.start_slot + args.count > 100:
        raise SystemExit("target slots must stay within 0..99")

    selected = available[args.from_point:args.from_point + args.count]
    if len(selected) < args.count:
        print(f"warning: only {len(selected)} generated points in that range")

    save_dir = find_save_directory(args.data)
    if not save_dir.is_dir():
        raise SystemExit(f"save directory not found: {save_dir}")

    stamp = datetime.now().strftime("%Y%m%d-%H%M%S")
    backup = save_dir / f"_pal4_story_backup_{stamp}"
    print(f"catalog: {args.catalog}")
    print(f"save   : {save_dir}")
    print(f"points : {args.from_point}..{args.from_point + len(selected) - 1} -> slots {args.start_slot}..")
    if not args.dry_run:
        backup.mkdir(exist_ok=True)

    mapping_path = args.catalog / "index.txt"
    lines = ["slot\tpoint\tlabel\tscene/block\tprogress\tcatalog_slot"]

    installed = 0
    for offset, (index, catalog_slot, point, dat) in enumerate(selected):
        slot = args.start_slot + offset
        target = save_dir / f"{slot}.dat"
        thumbnail = args.catalog / f"{catalog_slot}.png"
        print(f"slot {slot:3d} <- #{index:3d} {point['id']:<32} {point['scene']}/{point['block']}")
        lines.append("\t".join(str(v) for v in (
            slot, point["id"], point.get("label", ""), f"{point['scene']}/{point['block']}",
            point.get("progress", ""), catalog_slot)))
        if args.dry_run:
            continue

        backup.mkdir(exist_ok=True)
        for suffix in (".dat", ".png"):
            current = save_dir / f"{slot}{suffix}"
            if current.exists():
                shutil.copy2(current, backup / f"{slot}-{stamp}{suffix}")
        shutil.copy2(dat, target)
        if thumbnail.exists():
            shutil.copy2(thumbnail, save_dir / f"{slot}.png")
        installed += 1

    if not args.dry_run:
        # Keep the mapping next to the catalogue so the remaining points can
        # be swapped in later with --from-point/--count/--start-slot.
        mapping_path.write_text("\n".join(lines) + "\n", encoding="utf-8")
        print(f"installed {installed} saves; backup: {backup}")
        print(f"mapping: {mapping_path}")
    else:
        print(f"dry-run: would install {len(selected)} saves to {save_dir}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
