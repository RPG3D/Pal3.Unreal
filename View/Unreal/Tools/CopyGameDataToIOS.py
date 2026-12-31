#!/usr/bin/env python3
"""Sync PalUnreal game data into an iOS app's Documents container.

This is the transfer helper shared by tools/CopyGameDataToIOS.sh and
tools/CopyGameDataToIOS.ps1 (via CopyGameDataToMobile). It talks to
pymobiledevice3's HouseArrest/AFC API
directly instead of driving the interactive `apps afc` shell, whose
prompt_toolkit console reader cannot read commands from a redirected stdin on
Windows.

Each --copy takes a destination relative to the app's Documents folder and a
local file or directory. Directories are copied recursively with their
basename under the destination; files are copied into the destination
directory. Existing files with the same size are skipped. The app moves these
relay copies into the shared folder granted in Files when Import App Data is
tapped in the launcher's Data Folder panel.
"""

from __future__ import annotations

import argparse
import asyncio
import posixpath
import sys
from dataclasses import dataclass
from pathlib import Path

BUNDLE_ID = "com.github.rpg3d.dotnetpal.PalUnreal"
DOCUMENTS_ROOT = "/Documents"
LARGE_FILE = 32 * 1024 * 1024


@dataclass
class LocalEntry:
    path: Path
    relative: str
    size: int


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--copy",
        action="append",
        nargs=2,
        metavar=("DEST", "LOCAL"),
        help="copy LOCAL into Documents/DEST (repeatable)",
    )
    parser.add_argument("--udid", default=None, help="Target device UDID")
    parser.add_argument("--all-devices", action="store_true", help="sync every device unless --udid is set")
    parser.add_argument("--bundle", default=BUNDLE_ID, help="App bundle identifier")
    parser.add_argument("--dry-run", action="store_true", help="show changed files without writing")
    parser.add_argument(
        "--if-available",
        action="store_true",
        help="exit 2 without copying when no iOS device is connected",
    )
    parser.add_argument("--probe", action="store_true", help=argparse.SUPPRESS)
    args = parser.parse_args()
    if not args.probe and not args.copy:
        parser.error("--copy is required")
    return args


def make_plans(copies: list[list[str]]) -> list[dict]:
    plans = []
    by_destination = {}
    for destination, local in copies:
        destination = destination.strip("/")
        if not destination or ".." in destination.split("/"):
            raise ValueError(f"invalid destination: {destination!r}")
        item = Path(local)
        if not item.exists():
            raise FileNotFoundError(f"source not found: {item}")
        plan = by_destination.get(destination)
        if plan is None:
            plan = {"destination": destination, "items": []}
            by_destination[destination] = plan
            plans.append(plan)
        plan["items"].append(item)
    return plans


def local_entries(plan: dict) -> list[LocalEntry]:
    entries: list[LocalEntry] = []
    for item in plan["items"]:
        if item.is_dir():
            for path in item.rglob("*"):
                if not path.is_file():
                    continue
                relative = f"{item.name}/{path.relative_to(item).as_posix()}"
                if "\n" in relative or "\r" in relative:
                    raise ValueError(f"unsupported newline in filename: {relative}")
                entries.append(LocalEntry(path, relative, path.stat().st_size))
        elif item.is_file():
            entries.append(LocalEntry(item, item.name, item.stat().st_size))
    entries.sort(key=lambda entry: entry.relative)
    return entries


def item_size(item: Path) -> int:
    if not item.is_dir():
        return item.stat().st_size
    total = 0
    for path in item.rglob("*"):
        if path.is_file():
            total += path.stat().st_size
    return total


def print_plans(plans: list[dict]) -> None:
    total = 0
    for plan in plans:
        print(f"[{plan['destination']}]", flush=True)
        for item in plan["items"]:
            size = item_size(item)
            total += size
            print(f"  {item} ({size / (1024 * 1024):.1f} MiB)", flush=True)
    print(f"Total: {total / (1024 * 1024):.1f} MiB", flush=True)


async def remote_sizes(service, remote_dir: str) -> dict[str, int]:
    from pymobiledevice3.exceptions import AfcFileNotFoundError

    sizes: dict[str, int] = {}
    try:
        async for root, dirnames, filenames in service.walk(remote_dir):
            for name in filenames:
                path = posixpath.join(root, name)
                try:
                    attributes = await service.stat(path)
                except AfcFileNotFoundError:
                    continue
                if attributes.get("st_ifmt") == "S_IFREG":
                    sizes[path] = int(attributes["st_size"])
    except AfcFileNotFoundError:
        pass
    return sizes


async def ensure_dir(service, path: str, known: set[str]) -> None:
    if path in known:
        return
    if not await service.exists(path):
        await service.makedirs(path)
    known.add(path)


async def sync_plan(service, plan: dict, dry_run: bool, known_dirs: set[str]) -> tuple[int, int]:
    remote_dir = f"{DOCUMENTS_ROOT}/{plan['destination']}"
    exists = await service.exists(remote_dir)
    sizes = await remote_sizes(service, remote_dir) if exists else {}
    entries = local_entries(plan)

    pending: list[LocalEntry] = []
    for entry in entries:
        target = f"{remote_dir}/{entry.relative}"
        if sizes.get(target) == entry.size:
            continue
        pending.append(entry)

    skipped = len(entries) - len(pending)
    total_bytes = sum(entry.size for entry in pending)
    print(
        f"\n[{plan['destination']}] -> {remote_dir}\n"
        f"Files: {len(entries)}; skip: {skipped}; copy: {len(pending)} "
        f"({total_bytes / (1024 * 1024):.1f} MiB)",
        flush=True,
    )

    if dry_run:
        for entry in pending[:10]:
            print(f"  {entry.relative} ({entry.size} bytes)")
        if len(pending) > 10:
            print(f"  ... {len(pending) - 10} more")
        return len(pending), skipped

    if not pending:
        return 0, skipped

    if not sizes:
        # First copy into this destination: one recursive push per top-level
        # item is much faster than one AFC round trip per file.
        if not exists:
            await service.makedirs(remote_dir)
        for item in plan["items"]:
            await service.push(str(item), remote_dir, progress_bar=True)
    else:
        for index, entry in enumerate(pending, 1):
            target = f"{remote_dir}/{entry.relative}"
            await ensure_dir(service, posixpath.dirname(target), known_dirs)
            if index == 1 or index % 25 == 0 or index == len(pending):
                print(f"[{index}/{len(pending)}] {entry.relative}", flush=True)
            await service.push(str(entry.path), target, progress_bar=entry.size >= LARGE_FILE)

    verified = await remote_sizes(service, remote_dir)
    bad = [entry for entry in pending if verified.get(f"{remote_dir}/{entry.relative}") != entry.size]
    if bad:
        raise RuntimeError(f"Remote size verification failed for {len(bad)} file(s), first: {bad[0].relative}")

    return len(pending), skipped


async def sync_device(plans: list[dict], udid: str, bundle: str, dry_run: bool) -> None:
    from pymobiledevice3.lockdown import create_using_usbmux
    from pymobiledevice3.services.house_arrest import HouseArrestService

    lockdown = await create_using_usbmux(serial=udid)
    try:
        async with await HouseArrestService.create(
            lockdown, bundle_id=bundle, documents_only=True
        ) as service:
            known_dirs: set[str] = set()
            for plan in plans:
                await sync_plan(service, plan, dry_run, known_dirs)
    finally:
        await lockdown.close()


async def run(args: argparse.Namespace) -> int:
    from pymobiledevice3 import usbmux

    try:
        devices = await usbmux.list_devices()
    except Exception as error:
        if args.if_available:
            print(f"iOS: cannot query devices ({error}); skipped.", flush=True)
            return 2
        raise RuntimeError(f"iOS device query failed: {error}") from error
    if not devices:
        if args.if_available:
            print("iOS: no connected device, skipped.", flush=True)
            return 2
        raise RuntimeError("Device is not connected.")

    if args.udid:
        if not any(device.matches_udid(args.udid) for device in devices):
            raise RuntimeError(f"iOS device {args.udid} is not connected.")
        serials = [args.udid]
    elif args.all_devices:
        # usbmux can list the same device over both USB and Wi-Fi.
        serials = list({device.serial.replace("-", ""): device.serial for device in devices}.values())
    else:
        serials = [next((device for device in devices if device.is_usb), devices[-1]).serial]

    if args.probe:
        return 0

    plans = make_plans(args.copy)
    print_plans(plans)
    failed = False
    for serial in serials:
        print(f"Device: {serial}", flush=True)
        try:
            await sync_device(plans, serial, args.bundle, args.dry_run)
        except Exception as exc:
            print(f"[ERROR] iOS device {serial}: {exc}", file=sys.stderr)
            failed = True
    if failed:
        return 1
    print("Dry run complete. No files written." if args.dry_run else "Done. Data synced into the app's Documents container.")
    return 0


def main() -> int:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
        sys.stderr.reconfigure(encoding="utf-8", errors="replace")
    args = parse_args()
    try:
        return asyncio.run(run(args))
    except KeyboardInterrupt:
        print("Interrupted.", file=sys.stderr)
        return 130
    except Exception as exc:  # device/service errors are reported without a traceback
        print(f"[ERROR] {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
