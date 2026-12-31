"""Project the PAL workspace from a local DotNetPal checkout. Preview by default."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
BASELINE = ROOT / "Tools/dotnetpal-files.txt"
HISTORY = ROOT / "Tools/dotnetpal-sync-history.txt"
UE = "View/Unreal/"
ROOT_FILES = {"Directory.Build.props", "Directory.Packages.props", "DotNetPal.sln", "global.json", "LICENSE"}
PREFIXES = ("ModelController/", "View/Shared/", "View/Cli/", UE, "Tools/", "Tests/", "Docs/")
# Keep plugin revisions and project-local mobile tooling under SharpDemo control.
LOCAL = {UE + "Plugins/UnrealSharp", "Tools/sync-dotnetpal.py", "Tools/ue-compat.patch",
         "Tools/dotnetpal-files.txt", "Tools/dotnetpal-sync-history.txt", UE + "Script/Directory.Build.props"}
CONTRACT_PROPS = UE + "Script/GameHost.Contracts/Directory.Build.props"
CATALOG = "ModelController/Shared/Data/Games.json"
UE_CATALOG = UE + "Script/GameHost/Resources/Games.json"
GAMES = ["pal3", "pal3a", "pal4", "pal5", "pal5q"]


def included(name):
    if name in LOCAL or not (name in ROOT_FILES or name.startswith(PREFIXES)):
        return False
    # Allow only the Gujian 3 README gallery originals and thumbnails.
    if re.fullmatch(r"Docs/images/[0-9]+-[\w-]+-Gujian3-[\w-]+(?:\.png|-thumb\.jpg)", name):
        return True
    if name.startswith("Tests/Pal5GodotChecks/"):
        return False
    if name.startswith(UE + "Plugins/") or "gujian" in name.lower() or name.startswith(UE + "Tools/RuntimeCodecs/"):
        return False
    if name.endswith(("RuntimeCodecs_APL.xml", ".apk", ".rdc", ".so", ".dll", ".keystore", "-keys.json")):
        return False
    return True


def git(source, *args):
    return subprocess.check_output(["git", "-C", str(source), *args]).decode("utf-8")


def solution(text):
    # Drop both the project blocks and their build/nesting rows.
    removed = set()
    result = []
    for block in re.split(r'(?m)(^Project\(.*?^EndProject\r?\n)', text, flags=re.S):
        if block.startswith("Project(") and re.search(r'(?i)gujian|View\\(?:Unity|Godot)\\', block):
            removed.add(block.splitlines()[0].split('"')[-2])
        else:
            result.append(block)
    return "".join(line for line in "".join(result).splitlines(True)
                   if not any(key in line for key in removed))


def adapt(name, data):
    if name.startswith(UE + "Tools/") and name.endswith(".ps1"):
        data = data.replace(b"tools/ManagedModules/", b"Tools/ManagedModules/")
    if name == "DotNetPal.sln":
        return solution(data.decode("utf-8")).encode()
    if name in (CATALOG, UE_CATALOG):
        catalog = json.loads(data)
        catalog["games"] = [game for game in catalog["games"] if game["id"] in GAMES]
        if [game["id"] for game in catalog["games"]] != GAMES:
            raise ValueError("Unexpected PAL catalog: " + name)
        return (json.dumps(catalog, ensure_ascii=False, indent=2) + "\n").encode()
    if name == UE + "Script/GameHost/AGameHostDriver.DataFolder.cs":
        return data.replace("\u3001GUJIAN3".encode(), b"")
    # Keep the launcher's iOS transfer instructions aligned with the restored bundle ID.
    if name in ("ModelController/Pal.UI/Layouts/Pal3/Lang-en.json",
                UE + "Script/Pal3.Frontend/Layouts/Lang-en.json", UE + "Script/GameHost/AGameHostDriver.cs"):
        data = data.replace(b"com.github.rpg3d.dotnetpal.unreal", b"com.github.rpg3d.dotnetpal.PalUnreal")
    if name == UE + "Script/Pal3.Frontend/Layouts/Lang-en.json":
        return data.replace(b", GUJIAN3", b"")
    if name == UE + "Config/DefaultGame.ini":
        return re.sub(rb'(?im)^\+DirectoriesToAlwaysCook=.*gujian.*\n?', b'', data)
    if name == UE + "Source/RuntimeAssets/RuntimeAssets.Build.cs":
        return re.sub(rb'(?s)        // Optional locally built native codecs.*?RuntimeCodecs\.dll"\);\n', b'', data)
    if name == UE + "Tools/ScriptTools/ManagedUiLoadOrder.ps1":
        return re.sub(rb", 'Gujian3\.\w+'", b"", data)
    if name == UE + "Tools/ScriptTools/PublishEditorVariant.ps1":
        # Installed engines keep UBT and UAT's automation module records separately.
        record = b"""$record = Join-Path $repoRoot 'Intermediate/ScriptModules.UBT/UnrealSharp.Automation.json'
if (Test-Path -LiteralPath $record) {
    $modules = Join-Path $repoRoot 'Intermediate/ScriptModules'
    [void][IO.Directory]::CreateDirectory($modules)
    Copy-Item -LiteralPath $record -Destination $modules -Force
}
"""
        return data.replace(b"& $uat BuildUserGlue", record + b"& $uat BuildUserGlue")
    if name == UE + "Tools/ManagedModules/Tests/Program.cs":
        return re.sub(rb', "Gujian3\.\w+"', b'', data.replace(b', "gujian3"', b'').replace(b'six games', b'five games'))
    if name == "Tests/PalUiFramework.Tests/Program.cs":
        return data.replace(b'View/Godot/Data/GameLauncher.json', b'View/Unreal/Script/GameHost/Resources/GameLauncher.json').replace(
            b'"Godot/Data", "Unity/Assets/StreamingAssets/Data", ', b'')
    if name == "Tools/verify-boundaries.ps1":
        data = re.sub(rb"(?m)^# 4\. Gujian.*\n# capture files.*\n", b"# 4. Reject local data and captures.\n", data)
        data = re.sub(rb"(?s)# 5\. Unity .*?(?=# 6\.)", b"", data)
        data = data.replace(b"'View\\Godot', ", b"").replace(b",'View\\Unity\\Assets\\Scripts'", b"")
        return re.sub(rb"'View\\(?:Godot|Unity)\\[^']*',\s*", b"", data)
    if name == "Tools/sync-view-assets.ps1":
        text = data.decode("utf-8-sig")
        start = text.index("# Fonts are canonical")
        end = text.index("$unreal = ", start)
        text = text[:start] + "$fontCopies = 0\n" + text[end:text.index("# Canonical PAL catalog")]
        text = text[:text.index("    # The catalog")] + text[text.index("    $catalogFolder"):]
        return re.sub(r"(?m)^    \$catalog = \$catalog.Replace.*\n", "", text).rstrip().encode() + b"\n"
    return data


def normalized(data):
    return data if b"\0" in data else data.replace(b"\r\n", b"\n")


def digest(data):
    return hashlib.sha256(normalized(data)).hexdigest()


def snapshot(source, stage):
    tracked = git(source, "ls-files", "-z").split("\0")
    if UE + "PalUnreal.uproject" not in tracked or CATALOG not in tracked:
        raise ValueError("Expected a complete DotNetPal checkout at " + str(source))
    names = {f for f in tracked if included(f)}
    if ROOT == source or git(source, "rev-parse", "--show-prefix").strip():
        raise ValueError("Use a separate DotNetPal checkout root")
    # The mobile NuGet restore fix may still be untracked in the source checkout.
    if (source / CONTRACT_PROPS).is_file():
        names.add(CONTRACT_PROPS)
    for name in sorted(names):
        path = source / name
        if not path.is_file() or path.resolve() != path.absolute():
            raise ValueError("Missing or linked source file: " + name)
        data = path.read_bytes()
        if data.startswith(b"version https://git-lfs.github.com/spec/"):
            raise ValueError("LFS object unavailable: " + name)
        data = normalized(data)
        dest = stage / name
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(adapt(name, data))

    # Reapply mobile compatibility fixes before comparing against the previous export.
    subprocess.run(["git", "-c", "core.autocrlf=false", "apply", "--ignore-space-change", str(ROOT / "Tools/ue-compat.patch")],
                   cwd=stage, check=True)
    for path in ("DotNetPal.sln", UE + "Config/DefaultGame.ini", UE + "Tools/ManagedModules/Tests/Program.cs",
                 UE + "Tools/ScriptTools/ManagedUiLoadOrder.ps1"):
        if b"gujian" in (stage / path).read_bytes().lower():
            raise ValueError("Check excluded project references: " + path)
    for name in sorted(names):
        if name.endswith(".csproj"):
            project = stage / name
            for ref in ET.parse(project).iter("ProjectReference"):
                target = project.parent / ref.get("Include").replace("\\", "/")
                if not target.resolve().is_relative_to(stage) or not target.is_file():
                    raise ValueError(f"Missing reference from {name}: {target}")
    return {name: digest((stage / name).read_bytes()) for name in sorted(names)}


def sync_revision(source, revision):
    # A working-tree import may contain edits outside the recorded commit.
    changes = git(source, "diff", "--no-renames", "--name-only", "-z", revision, "--")
    dirty = any(included(name) for name in changes.split("\0"))
    if (source / CONTRACT_PROPS).is_file() and not git(source, "ls-files", "--", CONTRACT_PROPS):
        dirty = True
    return revision + (" dirty" if dirty else "")


def sync(source, apply):
    previous = {}
    if BASELINE.exists():
        for line in BASELINE.read_text(encoding="utf-8").splitlines():
            checksum, name = line.split("  ", 1)
            if not included(name) or ".." in Path(name).parts or "\\" in name or ":" in name:
                raise ValueError("Invalid baseline path: " + name)
            previous[name] = checksum

    if not previous:
        raise ValueError("Restore the tracked baseline before syncing")
    with tempfile.TemporaryDirectory() as folder:
        stage = Path(folder).resolve()
        revision = git(source, "rev-parse", "HEAD").strip()
        current = snapshot(source, stage)
        if previous and len(previous.keys() - current.keys()) > len(previous) // 4:
            raise ValueError("Large upstream removal. Check the source checkout and review the export scope.")
        updates, conflicts = [], []
        for name in sorted(previous.keys() | current.keys()):
            dest = ROOT / name
            if dest.resolve() != dest.absolute() or dest.is_dir():
                raise ValueError("Directory or linked destination: " + name)
            before, after = previous.get(name), current.get(name)
            if dest.is_file():
                data = dest.read_bytes()
                local = digest(data)
            else:
                local = None
            if local == after:
                continue
            # Local-only mobile edits are preserved until the same upstream file changes.
            if before == after and local is not None:
                continue
            if local != before:
                conflicts.append(name)
                continue
            action = "D" if after is None else "A" if before is None else "M"
            updates.append((action, name))
        print(f"{len(current)} files, {len(updates)} changes, {len(conflicts)} local conflicts")
        for name in conflicts:
            print("CONFLICT", name)
        if conflicts:
            raise SystemExit("Resolve local changes before syncing. No files written.")
        for action, name in updates:
            print(action, name)
        if apply and (updates or current != previous):
            entry = sync_revision(source, revision)
            if git(source, "rev-parse", "HEAD").strip() != revision:
                raise ValueError("DotNetPal HEAD changed during sync. Preview again.")
            for action, name in updates:
                dest = ROOT / name
                if action == "D":
                    dest.unlink()
                else:
                    dest.parent.mkdir(parents=True, exist_ok=True)
                    dest.write_bytes((stage / name).read_bytes())
            if current != previous:
                manifest = "".join(f"{value}  {name}\n" for name, value in current.items())
                pending = BASELINE.with_suffix(".tmp")
                pending.write_bytes(manifest.encode())
                pending.replace(BASELINE)
            with HISTORY.open("ab") as history:
                history.write((entry + "\n").encode("ascii"))
        return bool(updates or current != previous)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, default=ROOT.parent / "DotNetPal")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--apply", action="store_true", help="apply the preview, including upstream deletions")
    mode.add_argument("--check", action="store_true", help="exit 1 when an import is pending")
    args = parser.parse_args()
    changed = sync(args.source.resolve(), args.apply)
    if args.check and changed:
        raise SystemExit(1)
