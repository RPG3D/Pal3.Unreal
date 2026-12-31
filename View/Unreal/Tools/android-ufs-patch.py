"""Build a versioned Android UFS overlay from published DLLs and/or staged layouts."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
PROJECT = ROOT / "PalUnreal.uproject"
COOK = ROOT / "Saved/Cooked/Android"
MANAGED = ROOT / "Content/Managed/Android"
STAGED_LAYOUTS = ("Script/Shared/Layouts", "Script/Pal3.Frontend/Layouts", "Script/Pal4.Frontend/Layouts",
               "Script/Pal5.Frontend/Layouts", "Script/GameHost/Resources")


def inputs(args):
    paths = []
    for dll in args.dll:
        if not re.fullmatch(r"[A-Za-z0-9_.-]+\.dll", dll):
            raise ValueError(f"Expected an assembly filename: {dll}")
        paths.append(MANAGED / dll)
        if args.symbols:
            paths.append((MANAGED / dll).with_suffix(".pdb"))
    for name in args.layout:
        path = (ROOT / name).resolve()
        if not any(path.is_relative_to(ROOT / base) for base in STAGED_LAYOUTS):
            raise ValueError(f"Expected a staged layout path: {name}")
        if path.suffix == ".json":
            json.loads(path.read_text(encoding="utf-8-sig"))
        elif path.suffix == ".xml":
            ET.parse(path)
        else:
            raise ValueError(f"Expected JSON or XML: {name}")
        paths.append(path)
    if not paths:
        raise ValueError("Specify --dll and/or --layout")
    for path in paths:
        if not path.is_file() or path.stat().st_size == 0 or not path.resolve().is_relative_to(ROOT):
            raise ValueError(f"Missing or invalid input: {path}")
    return list(dict.fromkeys(paths))


def build(args):
    files = inputs(args)
    tool = Path(args.engine) / "Engine/Binaries/Win64/UnrealPak.exe"
    store = COOK / "ue.projectstore"
    if not tool.is_file() or not store.is_file():
        raise ValueError(f"Need UnrealPak and a completed Android cook: {tool}, {store}")
    base = f"PalUnreal-Managed_{args.version}_P"
    parent = ROOT / "Saved/AndroidPatches"
    parent.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix=base + "-", dir=parent))
    print(f"Build: {work}", flush=True)
    response, commands = work / "files.txt", work / "containers.txt"
    response.write_text("".join(
        f'"{path.as_posix()}" "../../../PalUnreal/{path.relative_to(ROOT).as_posix()}" -compress\n'
        for path in files), encoding="utf-8")
    pak = work / (base + ".pak")
    commands.write_text(f'-Output="{pak.with_suffix(".utoc").as_posix()}" -ContainerName={base}\n',
                        encoding="utf-8")

    def run(log, *params):
        output = work / (log + ".log")
        with output.open("wb") as stream:
            subprocess.run([tool, *params], cwd=ROOT, stdout=stream, stderr=subprocess.STDOUT, check=True)
        return output.read_text(encoding="utf-8-sig", errors="replace")

    run("pack", pak, f"-Create={response}", "-compressionformats=Zlib")
    run("test", pak, "-Test")
    listing = run("list", pak, "-List")
    mount = re.search(r'with mount point "([^"]+)"', listing)
    names = re.findall(r'Display: "([^"]+)" offset:', listing)
    expected = {"../../../PalUnreal/" + p.relative_to(ROOT).as_posix() for p in files}
    if not mount or {mount[1] + name for name in names} != expected:
        raise ValueError("Unexpected pak paths; inspect list.log")
    # No ResponseFile in this command: only an IoStore container header.
    # UnrealPak also emits global.* in the scratch directory. Never deploy it.
    run("iostore", PROJECT, f"-CreateGlobalContainer={work / 'global.utoc'}",
        f"-ProjectStore={store}", f"-CookedDirectory={COOK}", f"-Commands={commands}",
        "-patchpaddingalign=0", "-AlignForMemoryMapping=16",
        "-WriteBackMetadataToAssetRegistry=Disabled", "-platform=Android")
    result = work / "Paks"
    result.mkdir()
    for suffix in (".ucas", ".utoc", ".pak"):
        src = pak.with_suffix(suffix)
        if not src.stat().st_size:
            raise ValueError(f"Invalid output: {src}")
        src.rename(result / src.name)
    return result


def deploy(args, result):
    sdk = Path(os.environ.get("ANDROID_HOME", "")) / "platform-tools/adb.exe"
    adb = [shutil.which("adb") or str(sdk)]
    if args.serial:
        adb += ["-s", args.serial]

    def shell(command):
        return subprocess.check_output([*adb, "shell", command], text=True).strip()

    if not re.fullmatch(r"[A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z][A-Za-z0-9_]*)+", args.package):
        raise ValueError("Invalid Android package name")
    saved = f"/sdcard/Android/data/{args.package}/files/UnrealGame/PalUnreal/PalUnreal/Saved"
    dest = saved + "/Paks"
    shell(f"test -d {saved} && mkdir -p {dest}")
    for name in shell(f"ls -1 {dest}").splitlines():
        match = re.search(r"_(\d+)_P\.(?:pak|utoc|ucas)$", name)
        if match and int(match[1]) >= args.version:
            raise ValueError(f"Use a higher version than {name}; no files replaced")
    # Transfer and verify all three files before publishing the pak last.
    pending = []
    for suffix in ("ucas", "utoc", "pak"):
        path, = result.glob("*." + suffix)
        remote = f"{dest}/{path.name}"
        shell(f"test ! -e {remote}")
        subprocess.run([*adb, "push", path, remote + ".tmp"], check=True)
        if shell(f"sha256sum {remote}.tmp").split()[0] != hashlib.sha256(path.read_bytes()).hexdigest():
            raise ValueError(f"Transfer mismatch: {path.name}")
        pending.append(remote)
    for remote in pending:
        shell(f"mv {remote}.tmp {remote}")
    print(f"Verified: {dest}. Restart the app when ready; no process was stopped.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--engine", default=os.environ.get("UE_ROOT", "D:/Code/UE5"))
    parser.add_argument("--version", required=True, type=int)
    parser.add_argument("--dll", action="append", default=[], help="Published filename in Content/Managed/Android, repeatable")
    parser.add_argument("--symbols", action="store_true")
    parser.add_argument("--layout", "--json", action="append", default=[], help="Staged JSON or XML layout, repeatable")
    parser.add_argument("--push", action="store_true")
    parser.add_argument("--serial")
    parser.add_argument("--package", default="com.github.rpg3d.dotnetpal.unreal")
    args = parser.parse_args()
    if not 1 <= args.version <= 1000000:
        parser.error("Use a positive patch sequence number up to 1000000")
    try:
        output = build(args)
        print(f"Patch: {output}")
        if args.push:
            deploy(args, output)
    except (OSError, ValueError, ET.ParseError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"{error}\n")
