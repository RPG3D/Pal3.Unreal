# Sourced by the two Mac matrix builds. Keep unrelated settings and restore the
# exact input files even if a later UAT/UBT step fails or is interrupted.
case "$1" in Android|IOS) ;; *) exit 2 ;; esac
editor_ini="$PROJ/Config/DefaultEngine.ini"
target_ini="$PROJ/Config/$1/${1}Engine.ini"
sdk_rules="$PROJ/Plugins/UnrealSharp/Source/ThirdParty/DotNetRuntimeSDK/DotNetRuntimeSDK.Build.cs"
mkdir -p "$PROJ/Intermediate"
ini_backup="$(mktemp -d "$PROJ/Intermediate/runtime-ini.XXXXXXXX")"
cp -p "$editor_ini" "$ini_backup/editor"
if [[ -f "$target_ini" ]]; then cp -p "$target_ini" "$ini_backup/target"; fi

restore_ini_file() {
  local path="$1" backup="$ini_backup/$2"
  if [[ -f "$backup.active" ]] && ! cmp -s "$path" "$backup.active"; then
    echo "Config changed during build. Keeping $path and backup in $ini_backup" >&2
    return 1
  fi
  if [[ -f "$backup" ]]; then cp -p "$backup" "$path"; else rm -f "$path"; fi
}

restore_runtime_ini() {
  local result=$? restored=1
  trap - EXIT INT TERM HUP
  restore_ini_file "$editor_ini" editor || restored=0
  restore_ini_file "$target_ini" target || restored=0
  # UBT caches the selected native runtime even after an ini-only change.
  touch -c "$sdk_rules"
  if [[ $restored == 0 ]]; then exit 1; fi
  rm -f "$ini_backup/editor" "$ini_backup/target" "$ini_backup/editor.active" "$ini_backup/target.active"
  rmdir "$ini_backup"
  exit "$result"
}
trap restore_runtime_ini EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
trap 'exit 129' HUP

python3 - "$editor_ini" "$EDITOR_RT" "$target_ini" "$TARGET_RT" <<'PY'
from pathlib import Path
import re, sys

def update(path, key, value):
    raw = path.read_bytes() if path.exists() else b''
    text = raw.decode('utf-8-sig')
    newline = '\r\n' if '\r\n' in text else '\n'
    # UE may repeat sections. Replace only this key, leaving all other lines intact.
    lines = []
    active = False
    insert = None
    for line in text.splitlines(keepends=True):
        if line.strip().startswith('['):
            active = line.strip().lower() == '[unrealsharp]'
            if active:
                insert = len(lines) + 1
        if active and re.match(r'^\s*' + key + r'\s*=', line, re.I):
            insert = len(lines)
            continue
        lines.append(line)
    if lines and not lines[-1].endswith('\n'):
        lines[-1] += newline
    if insert is None:
        lines.append('[UnrealSharp]' + newline)
        insert = len(lines)
    lines.insert(insert, key + '=' + value + newline)
    data = ''.join(lines)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data.encode('utf-8-sig' if raw.startswith(b'\xef\xbb\xbf') else 'utf-8'))

update(Path(sys.argv[1]), 'DotNetRuntimeEditor', sys.argv[2])
update(Path(sys.argv[3]), 'DotNetRuntime', sys.argv[4])
PY
cp "$editor_ini" "$ini_backup/editor.active"
cp "$target_ini" "$ini_backup/target.active"
touch -c "$sdk_rules"

# UBT caches native headers per platform, but UnrealSharp shares UHT/Game.
# Keep the key compatible with BuildAndroid.bat and Tools/PackageGame.ps1.
build_mobile_game() {
  local platform="$1" config="$2"
  local glue="$PROJ/Intermediate/UnrealSharp/UHT/Game"
  local key="$platform-arm64-$config"
  local args=(PalUnreal "$platform" "$config" -project="$UPROJECT" -architecture=arm64 -SkipDeploy)
  if [[ ! -f "$glue/PalUnreal/PalUnreal.csproj" ]] || ! grep -Fqx "$key" "$glue/LastBuildTarget.txt" 2>/dev/null; then
    args+=(-ForceHeaderGeneration)
  fi
  "$BUILD" "${args[@]}" || return 1
  [[ -f "$glue/PalUnreal/PalUnreal.csproj" ]] || { echo "Missing $platform Game glue"; return 1; }
  if [[ -f "$PROJ/Intermediate/ScriptModules.UBT/UnrealSharp.Automation.json" ]]; then
    mkdir -p "$PROJ/Intermediate/ScriptModules"
    cp "$PROJ/Intermediate/ScriptModules.UBT/UnrealSharp.Automation.json" "$PROJ/Intermediate/ScriptModules/"
  fi
  printf '%s\n' "$key" > "$glue/LastBuildTarget.txt"
}
