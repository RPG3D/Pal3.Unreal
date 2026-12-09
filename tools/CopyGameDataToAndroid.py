#!/usr/bin/env python3
"""Copy PAL3/PAL3A/PAL4 data to an Android device's Download folder.

This is the macOS counterpart of tools/CopyGameDataToAndroid.ps1. It keeps the
same source discovery and size-only incremental sync, but runs adb directly so
CopyGameDataToMobile.sh can use it without Windows PowerShell.
"""

from __future__ import annotations

import argparse
import hashlib
import os
import posixpath
import re
import shlex
import shutil
import string
import subprocess
import sys
import tarfile
import tempfile
import uuid
from collections import defaultdict
from dataclasses import dataclass
from pathlib import Path

DOWNLOAD_ROOT = "/sdcard/Download"
TAR_THRESHOLD = 128
PUSH_BATCH = 32
STAGING_PREFIX = ".paldata-upload-"


@dataclass
class LocalFile:
    path: Path
    relative: str
    size: int


@dataclass
class Plan:
    game: str
    source: Path
    destination: str
    files: list[LocalFile]


@dataclass
class Pending:
    target: str
    file: LocalFile


def steam_libraries() -> list[Path]:
    libraries: list[Path] = []
    if os.name == "nt":
        for letter in string.ascii_uppercase:
            root = Path(f"{letter}:\\")
            if not root.exists():
                continue
            libraries += [
                root / "Program Files (x86)" / "Steam" / "steamapps" / "common",
                root / "SteamLibrary" / "steamapps" / "common",
            ]
    elif sys.platform == "darwin":
        libraries.append(Path.home() / "Library" / "Application Support" / "Steam" / "steamapps" / "common")
        for base in Path("/Volumes").glob("*"):
            libraries += [
                base / "Program Files (x86)" / "Steam" / "steamapps" / "common",
                base / "SteamLibrary" / "steamapps" / "common",
            ]
    else:
        libraries += [
            Path.home() / ".steam" / "steam" / "steamapps" / "common",
            Path.home() / ".local" / "share" / "Steam" / "steamapps" / "common",
        ]

    unique: list[Path] = []
    seen = set()
    for library in libraries:
        if library.is_dir():
            key = str(library.resolve())
            if key not in seen:
                seen.add(key)
                unique.append(library)
    return unique


def find_install(libraries: list[Path], override: str, folder: str, marker: str) -> Path | None:
    candidates = [Path(override).expanduser()] if override else [library / folder for library in libraries]
    for candidate in candidates:
        if (candidate / marker).is_file():
            return candidate
        # --pal4-path may point directly at the gamedata directory.
        if folder == "Chinese Paladin 4" and (candidate / "script.cpk").is_file():
            return candidate
    return None


def collect_files(source: Path, items: list[Path]) -> list[LocalFile]:
    files: list[LocalFile] = []
    for item in items:
        if item.is_dir():
            for path in item.rglob("*"):
                if not path.is_file():
                    continue
                relative = path.relative_to(source).as_posix()
                if "\n" in relative or "\r" in relative:
                    raise ValueError(f"unsupported newline in filename: {relative}")
                files.append(LocalFile(path, relative, path.stat().st_size))
        elif item.is_file():
            relative = item.name
            files.append(LocalFile(item, relative, item.stat().st_size))
    files.sort(key=lambda entry: entry.relative)
    return files


def build_plans(game: str, args: argparse.Namespace) -> list[Plan]:
    libraries = steam_libraries()
    definitions = [
        ("pal3", "PAL3", args.pal3_path, "basedata/basedata.cpk", "PAL3"),
        ("pal3a", "PAL3A", args.pal3a_path, "basedata/basedata.cpk", "PAL3A"),
        ("pal4", "Chinese Paladin 4", args.pal4_path, "gamedata/script.cpk", "PAL4/gamedata"),
    ]
    plans: list[Plan] = []

    for game_id, folder, override, marker, destination in definitions:
        if game not in ("all", game_id):
            continue
        install = find_install(libraries, override, folder, marker)
        if install is None:
            raise FileNotFoundError(f"Cannot find {game_id} data. Use --{game_id}-path or {game_id.upper()}_DATA_PATH.")
        install = install.resolve()

        if game_id == "pal4":
            gamedata = install if (install / "script.cpk").is_file() else install / "gamedata"
            if not (gamedata / "scenedata.cpk").is_file():
                raise FileNotFoundError("PAL4 scenedata.cpk is missing.")
            source = gamedata
            items = sorted(source.iterdir(), key=lambda path: path.name)
        else:
            source = install
            items = []
            for name in ("basedata", "scene", "music", "movie", "snd"):
                path = source / name
                if not path.is_dir():
                    raise FileNotFoundError(f"Missing data folder: {path}")
                items.append(path)

        plans.append(
            Plan(
                game=game_id,
                source=source,
                destination=f"{DOWNLOAD_ROOT}/{destination}",
                files=collect_files(source, items),
            )
        )

    if game in ("all", "pal4"):
        movies = Path(args.pal4_movies).expanduser() if args.pal4_movies else (
            Path(__file__).resolve().parent.parent / "Saved" / "Movies" / "PAL4-movies"
        )
        if args.pal4_movies and not movies.is_dir():
            raise FileNotFoundError(f"PAL4 movie directory not found: {movies}")
        if movies.is_dir():
            mp4s = sorted(movies.glob("*.mp4"), key=lambda path: path.name)
            if mp4s:
                plans.append(
                    Plan(
                        game="pal4",
                        source=movies,
                        destination=f"{DOWNLOAD_ROOT}/PAL4/movies",
                        files=collect_files(movies, mp4s),
                    )
                )

    if not plans:
        raise FileNotFoundError("No game data selected.")
    return plans


def find_adb(explicit: str | None) -> str:
    if explicit:
        candidate = Path(explicit).expanduser()
        if candidate.is_file():
            return str(candidate)
        found = shutil.which(explicit)
        if found:
            return found
        raise FileNotFoundError(f"adb not found: {explicit}")

    for name in ("adb", "adb.exe"):
        found = shutil.which(name)
        if found:
            return found

    sdk_roots = [os.environ.get("ANDROID_HOME"), os.environ.get("ANDROID_SDK_ROOT")]
    if os.name == "nt":
        local = os.environ.get("LOCALAPPDATA")
        if local:
            sdk_roots.append(str(Path(local) / "Android" / "Sdk"))
    else:
        sdk_roots += [str(Path.home() / "Library" / "Android" / "sdk"), str(Path.home() / "Android" / "Sdk")]
    for root in sdk_roots:
        if not root:
            continue
        candidate = Path(root) / "platform-tools" / ("adb.exe" if os.name == "nt" else "adb")
        if candidate.is_file():
            return str(candidate)
    raise FileNotFoundError("adb not found. Install Android platform-tools or pass --adb.")


def adb_run(adb: str, serial: str | None, arguments: list[str], capture: bool = True) -> str:
    command = [adb]
    if serial:
        command += ["-s", serial]
    command += arguments
    if capture:
        result = subprocess.run(
            command,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            encoding="utf-8",
            errors="replace",
        )
        output = result.stdout or ""
        if result.returncode != 0:
            raise RuntimeError(f"adb failed ({result.returncode}): {' '.join(arguments)}\n{output.strip()}")
        return output

    # Push progress is written to stderr; let adb inherit the console so large
    # transfers show progress instead of staying silent for minutes.
    result = subprocess.run(command)
    if result.returncode != 0:
        raise RuntimeError(f"adb failed ({result.returncode}): {' '.join(arguments)}")
    return ""


def list_devices(adb: str) -> list[str]:
    output = adb_run(adb, None, ["devices"])
    devices = []
    for line in output.splitlines():
        match = re.match(r"^(\S+)\s+device$", line.strip())
        if match:
            devices.append(match.group(1))
    return devices


def pick_serial(devices: list[str], serial: str | None) -> str:
    if serial:
        if serial not in devices:
            raise RuntimeError(f"Android device {serial} is not online/authorized. Check adb devices.")
        return serial
    if len(devices) != 1:
        raise RuntimeError("Connect exactly one authorized Android device, or pass --serial. Check adb devices.")
    return devices[0]


def remote_sizes(adb: str, serial: str, directory: str) -> dict[str, int]:
    quoted = shlex.quote(directory)
    script = f"if [ -d {quoted} ]; then find {quoted} -type f -exec stat -c '%s %n' {{}} +; fi"
    output = adb_run(adb, serial, ["shell", script])
    sizes: dict[str, int] = {}
    for line in output.splitlines():
        match = re.match(r"^(\d+)\s+(.+)$", line)
        if match:
            sizes[match.group(2)] = int(match.group(1))
    return sizes


def shell(adb: str, serial: str, script: str) -> None:
    adb_run(adb, serial, ["shell", script])


def cleanup_directory(serial: str) -> Path:
    cache = Path(os.environ.get("XDG_CACHE_HOME") or Path.home() / ".cache")
    device_key = hashlib.sha256(serial.encode("utf-8")).hexdigest()
    return cache / "sharpdemo" / "android-upload-cleanup" / device_key


def staging_path(upload_id: str) -> str:
    return f"{DOWNLOAD_ROOT}/{STAGING_PREFIX}{upload_id}"


def recover_staging(adb: str, serial: str) -> None:
    for marker in cleanup_directory(serial).glob("*"):
        if re.fullmatch(r"[0-9a-f]{32}", marker.name) and marker.is_file():
            shell(adb, serial, f"rm -rf -- {shlex.quote(staging_path(marker.name))}")
            marker.unlink(missing_ok=True)


def chunks(items: list[Pending], size: int):
    for offset in range(0, len(items), size):
        yield items[offset : offset + size]


def create_archive(entries: list[Pending]) -> Path:
    handle, name = tempfile.mkstemp(suffix=".tar", prefix="paldata-")
    os.close(handle)
    archive = Path(name)
    try:
        with tarfile.open(archive, "w") as tar:
            for entry in entries:
                tar.add(entry.file.path, arcname=entry.file.path.name)
    except BaseException:
        archive.unlink(missing_ok=True)
        raise
    return archive


def upload_plan(plan: Plan, adb: str, serial: str, dry_run: bool) -> tuple[int, int]:
    remote = remote_sizes(adb, serial, plan.destination)
    pending: list[Pending] = []
    skipped = 0
    for local in plan.files:
        target = f"{plan.destination}/{local.relative}"
        if remote.get(target) == local.size:
            skipped += 1
        else:
            pending.append(Pending(target, local))

    total_bytes = sum(entry.file.size for entry in pending)
    print(
        f"\n[{plan.game}] -> {plan.destination}\n"
        f"Files: {len(plan.files)}; skip: {skipped}; copy: {len(pending)} "
        f"({total_bytes / (1024 * 1024):.1f} MiB)",
        flush=True,
    )

    if dry_run:
        for entry in pending[:10]:
            print(f"  {entry.file.relative} ({entry.file.size} bytes)")
        if len(pending) > 10:
            print(f"  ... {len(pending) - 10} more")
        return len(pending), skipped

    groups: dict[str, list[Pending]] = defaultdict(list)
    for entry in pending:
        groups[posixpath.dirname(entry.target)].append(entry)

    copied = 0
    for directory, entries in groups.items():
        upload_id = uuid.uuid4().hex
        staging = staging_path(upload_id)

        archive: Path | None = None
        try:
            shell(adb, serial, f"mkdir -p {shlex.quote(directory)} && mkdir {shlex.quote(staging)}")
            if len(entries) >= TAR_THRESHOLD:
                archive = create_archive(entries)
                remote_archive = f"{staging}/{archive.name}"
                print(f"Packing/pushing {len(entries)} changed files in {directory}", flush=True)
                adb_run(adb, serial, ["push", str(archive), remote_archive], capture=False)
                shell(adb, serial, f"tar -xf {shlex.quote(remote_archive)} -C {shlex.quote(staging)} && rm -f {shlex.quote(remote_archive)}")
                publish = list(chunks(entries, PUSH_BATCH))
            else:
                publish = []
                for batch in chunks(entries, PUSH_BATCH):
                    sources = [str(entry.file.path) for entry in batch]
                    adb_run(adb, serial, ["push", *sources, staging + "/"], capture=False)
                    publish.append(batch)

            for batch in publish:
                moves = " ".join(shlex.quote(f"{staging}/{entry.file.path.name}") for entry in batch)
                shell(adb, serial, f"mv -f {moves} {shlex.quote(directory + '/')}")
                copied += len(batch)
                print(f"[{copied}/{len(pending)}] {directory}", flush=True)
        finally:
            try:
                shell(adb, serial, f"rm -rf -- {shlex.quote(staging)}")
            except (OSError, RuntimeError) as exc:
                print(f"[WARNING] Could not clean up {staging}: {exc}", file=sys.stderr)
                # If the device disconnected, remove this transfer's staging directory on the next write.
                try:
                    cleanup = cleanup_directory(serial)
                    cleanup.mkdir(parents=True, exist_ok=True)
                    (cleanup / upload_id).touch()
                except OSError as error:
                    print(f"[WARNING] Could not record deferred cleanup: {error}", file=sys.stderr)
            if archive is not None:
                archive.unlink(missing_ok=True)

    if pending:
        verified = remote_sizes(adb, serial, plan.destination)
        for entry in pending:
            if verified.get(entry.target) != entry.file.size:
                raise RuntimeError(f"Remote size verification failed: {entry.target}")

    return copied, skipped


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Copy PAL3/PAL3A/PAL4 data to an Android device's Download folder.",
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog=(
            "Examples:\n"
            "  CopyGameDataToAndroid.py all --dry-run\n"
            "  CopyGameDataToAndroid.py pal4\n"
            "  CopyGameDataToAndroid.py all --serial DEVICE_SERIAL"
        ),
    )
    parser.add_argument("game", nargs="?", default="all", type=str.lower, choices=("all", "pal3", "pal3a", "pal4"))
    parser.add_argument("--serial", default=os.environ.get("ANDROID_SERIAL"), help="adb serial when several devices are connected")
    parser.add_argument("--all-devices", action="store_true", help="sync every device unless --serial is set")
    parser.add_argument("--pal3-path", default=os.environ.get("PAL3_DATA_PATH"), help="override PAL3 install directory")
    parser.add_argument("--pal3a-path", default=os.environ.get("PAL3A_DATA_PATH"), help="override PAL3A install directory")
    parser.add_argument("--pal4-path", default=os.environ.get("PAL4_DATA_PATH"), help="PAL4 install or gamedata directory")
    parser.add_argument("--pal4-movies", default=os.environ.get("PAL4_MOVIES_PATH"), help="pre-converted PAL4 MP4 directory")
    parser.add_argument("--adb", help="adb executable (otherwise PATH/Android SDK)")
    parser.add_argument("--dry-run", action="store_true", help="show changed files without writing")
    parser.add_argument(
        "--if-available",
        action="store_true",
        help="exit 2 if adb or Android devices are unavailable",
    )
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    try:
        try:
            adb = find_adb(args.adb)
        except FileNotFoundError:
            if args.if_available and not args.adb:
                print("Android: no adb/device, skipped.")
                return 2
            raise
        devices = list_devices(adb)
        if not devices and args.if_available:
            print("Android: no connected device, skipped.")
            return 2
        serials = devices if args.all_devices and not args.serial else [pick_serial(devices, args.serial)]

        plans = build_plans(args.game, args)
        for plan in plans:
            total = sum(entry.size for entry in plan.files)
            print(f"[{plan.game}] {plan.source} -> {plan.destination} ({len(plan.files)} files, {total / (1024 * 1024):.1f} MiB)")

        failed = False
        for serial in serials:
            print(f"Device: {serial}", flush=True)
            try:
                if not args.dry_run:
                    recover_staging(adb, serial)
                total_copied = 0
                total_skipped = 0
                for plan in plans:
                    copied, skipped = upload_plan(plan, adb, serial, args.dry_run)
                    total_copied += copied
                    total_skipped += skipped
                mode = "DRY RUN (no writes)" if args.dry_run else "DONE"
                print(f"\n{mode}: {total_skipped} skipped; {total_copied} copied/planned.")
            except Exception as exc:
                print(f"[ERROR] Android device {serial}: {exc}", file=sys.stderr)
                failed = True
        return 1 if failed else 0
    except KeyboardInterrupt:
        print("Interrupted.", file=sys.stderr)
        return 130
    except Exception as exc:
        print(f"[ERROR] {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
