#!/bin/bash
# CopyGameDataToIOS.sh - copy original PAL3/PAL3A/PAL4 data into PalUnreal's
# iOS Documents container, mirroring CopyGameDataToAndroid.bat.
#
# iOS has no shared "Download" directory. The app reads:
#   Documents/PAL3, Documents/PAL3A, Documents/PAL4/gamedata
# (and optional pre-converted PAL4 MP4s in Documents/PAL4/movies).
#
# Requires pymobiledevice3 on this Mac and a paired/unlocked iPad:
#   pipx/uv/pip install pymobiledevice3   (this Mac already has it)
# The iPad must be awake; the script only uses the app's AFC container and
# never launches the game.
#
# Usage: ./CopyGameDataToIOS.sh [all|pal3|pal3a|pal4] [options]
set -euo pipefail

PROJ="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
BUNDLE_ID="com.github.rpg3d.dotnetpal.PalUnreal"
GAME="all"
UDID=""
PAL3_OVERRIDE="${PAL3_DATA_PATH:-}"
PAL3A_OVERRIDE="${PAL3A_DATA_PATH:-}"
PAL4_OVERRIDE="${PAL4_DATA_PATH:-}"
PAL4_MOVIES_OVERRIDE="${PAL4_MOVIES_PATH:-}"
DRY_RUN=0
IF_AVAILABLE=0
ALL_DEVICES=0

usage() {
  cat <<'EOF'
CopyGameDataToIOS.sh [all|pal3|pal3a|pal4] [options]
  --udid UDID          Target iPad UDID (default: the only/first device).
  --pal3-path PATH     Original PAL3 install directory.
  --pal3a-path PATH    Original PAL3A install directory.
  --pal4-path PATH     PAL4 install directory or its gamedata directory.
  --pal4-movies PATH   Pre-converted PAL4 MP4 directory
                       (default: Saved/Movies/PAL4-movies when present).
  --dry-run            Show files whose size differs; no device writes.
  --if-available       Exit 2 if iOS tools or devices are unavailable.
  --all-devices        Sync every connected device unless --udid is set.
  -h, --help           Show this help.

Scans ~/Library/Application Support/Steam/steamapps/common and
/Volumes/*/.../Steam/steamapps/common. PAL3_DATA_PATH/PAL3A_DATA_PATH/
PAL4_DATA_PATH/PAL4_MOVIES_PATH are also accepted as environment overrides.

Destinations inside the app container:
  PAL3, PAL3A                 (basedata, scene, music, movie, snd)
  PAL4/gamedata               (all files)
  PAL4/movies                 (optional *.mp4)
Existing files with the same size are skipped; no deletions/mirroring.
EOF
}

while [ $# -gt 0 ]; do
  case "$1" in
    all|pal3|pal3a|pal4) GAME="$1"; shift ;;
    --udid) UDID="${2:?missing UDID}"; shift 2 ;;
    --udid=*) UDID="${1#*=}"; shift ;;
    --pal3-path) PAL3_OVERRIDE="${2:?missing path}"; shift 2 ;;
    --pal3a-path) PAL3A_OVERRIDE="${2:?missing path}"; shift 2 ;;
    --pal4-path) PAL4_OVERRIDE="${2:?missing path}"; shift 2 ;;
    --pal4-movies) PAL4_MOVIES_OVERRIDE="${2:?missing path}"; shift 2 ;;
    --dry-run) DRY_RUN=1; shift ;;
    --if-available) IF_AVAILABLE=1; shift ;;
    --all-devices) ALL_DEVICES=1; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Unknown argument: $1" >&2; usage; exit 1 ;;
  esac
done

unavailable() {
  if [ "$IF_AVAILABLE" = "1" ]; then
    echo "iOS: $1 Skipped." >&2
    exit 2
  fi
  echo "$1" >&2
  exit 1
}

PYM3D="$(command -v pymobiledevice3 || true)"
if [ -z "$PYM3D" ] && [ -x "$HOME/.local/venvs/pymobiledevice3/bin/pymobiledevice3" ]; then
  PYM3D="$HOME/.local/venvs/pymobiledevice3/bin/pymobiledevice3"
fi
[ -n "$PYM3D" ] || unavailable "pymobiledevice3 not found. Install it (pip/uv/pipx)."

find_python() { # python interpreter belonging to the pymobiledevice3 install
  local cli="$1" candidate shebang
  for candidate in "$(dirname "$cli")/python3" "$(dirname "$cli")/python"; do
    if [ -x "$candidate" ]; then printf '%s\n' "$candidate"; return 0; fi
  done
  shebang="$(head -n 1 "$cli" 2>/dev/null || true)"
  case "$shebang" in
    '#!'*)
      shebang="${shebang#\#!}"
      shebang="${shebang%% *}"
      if [ -x "$shebang" ]; then printf '%s\n' "$shebang"; return 0; fi
      ;;
  esac
  return 1
}
PYTHON="$(find_python "$PYM3D")" || unavailable "Cannot locate the Python interpreter for pymobiledevice3."
"$PYTHON" -c 'import pymobiledevice3' >/dev/null 2>&1 || unavailable "The Python at $PYTHON cannot import pymobiledevice3."

ARGS=("$PROJ/tools/CopyGameDataToIOS.py" --bundle "$BUNDLE_ID")
if [ -n "$UDID" ]; then ARGS+=(--udid "$UDID"); fi
if [ "$ALL_DEVICES" = "1" ]; then ARGS+=(--all-devices); fi
if [ "$IF_AVAILABLE" = "1" ]; then
  ARGS+=(--if-available)
  "$PYTHON" "${ARGS[@]}" --probe
fi

# Steam libraries this Mac may use.
STEAM_DIRS=()
[ -d "$HOME/Library/Application Support/Steam/steamapps/common" ] && \
  STEAM_DIRS+=("$HOME/Library/Application Support/Steam/steamapps/common")
for d in "/Volumes/"*"/Program Files (x86)/Steam/steamapps/common" "/Volumes/"*"/SteamLibrary/steamapps/common"; do
  [ -d "$d" ] && STEAM_DIRS+=("$d")
done

trim_path() { printf '%s' "${1%/}"; }

find_install() { # override folder marker -> prints install dir
  local override="$1" folder="$2" marker="$3" candidate
  if [ -n "$override" ]; then
    candidate="$(trim_path "$override")"
    if [ -e "$candidate/$marker" ]; then printf '%s\n' "$candidate"; return 0; fi
    # --pal4-path may point straight at the gamedata directory.
    if [ "$folder" = "Chinese Paladin 4" ] && [ -e "$candidate/script.cpk" ]; then
      printf '%s\n' "$candidate"; return 0
    fi
    return 1
  fi
  for candidate in "${STEAM_DIRS[@]+"${STEAM_DIRS[@]}"}"; do
    candidate="$candidate/$folder"
    if [ -e "$candidate/$marker" ]; then printf '%s\n' "$candidate"; return 0; fi
  done
  return 1
}

# ---- plan -------------------------------------------------------------------
PLAN_GAMES=()
PLAN_DESTS=()       # parent dir relative to Documents
PLAN_ITEMS=()       # local path(s), newline-free (spaces allowed)

plan_game() { # id display source destination_relative
  local id="$1" name="$2" src="$3" dest="$4"
  local folders=(basedata scene music movie snd)
  if [ "$id" = "pal4" ]; then
    [ -e "$src/script.cpk" ] || { echo "PAL4 script.cpk missing: $src" >&2; exit 1; }
    [ -e "$src/scenedata.cpk" ] || { echo "PAL4 scenedata.cpk missing: $src" >&2; exit 1; }
    folders=()
  fi
  local items=()
  if [ "$id" = "pal4" ]; then
    for item in "$src"/*; do
      [ -e "$item" ] || continue
      items+=("$item")
    done
  else
    for item in "${folders[@]}"; do
      [ -d "$src/$item" ] || { echo "$name data folder missing: $src/$item" >&2; exit 1; }
      items+=("$src/$item")
    done
  fi
  PLAN_GAMES+=("$id")
  PLAN_DESTS+=("$dest")
  PLAN_ITEMS+=("$(printf '%s\n' "${items[@]}")")
}

if [ "$GAME" = "all" ] || [ "$GAME" = "pal3" ]; then
  SRC="$(find_install "$PAL3_OVERRIDE" "PAL3" "basedata/basedata.cpk")" || {
    echo "Cannot find PAL3 data; pass --pal3-path or PAL3_DATA_PATH." >&2; exit 1; }
  plan_game pal3 "PAL3" "$SRC" "PAL3"
fi
if [ "$GAME" = "all" ] || [ "$GAME" = "pal3a" ]; then
  SRC="$(find_install "$PAL3A_OVERRIDE" "PAL3A" "basedata/basedata.cpk")" || {
    echo "Cannot find PAL3A data; pass --pal3a-path or PAL3A_DATA_PATH." >&2; exit 1; }
  plan_game pal3a "PAL3A" "$SRC" "PAL3A"
fi
if [ "$GAME" = "all" ] || [ "$GAME" = "pal4" ]; then
  SRC="$(find_install "$PAL4_OVERRIDE" "Chinese Paladin 4" "gamedata/script.cpk")" || {
    echo "Cannot find PAL4 data; pass --pal4-path or PAL4_DATA_PATH." >&2; exit 1; }
  if [ -e "$SRC/script.cpk" ]; then PAL4_GAMEDATA="$SRC"; else PAL4_GAMEDATA="$SRC/gamedata"; fi
  plan_game pal4 "PAL4" "$PAL4_GAMEDATA" "PAL4/gamedata"

  MOVIES="$PAL4_MOVIES_OVERRIDE"
  if [ -n "$MOVIES" ] && [ ! -d "$MOVIES" ]; then
    echo "PAL4 movie directory not found: $MOVIES" >&2
    exit 1
  fi
  [ -n "$MOVIES" ] || MOVIES="$PROJ/Saved/Movies/PAL4-movies"
  if [ -d "$MOVIES" ]; then
    MOVIE_LIST=""
    for item in "$MOVIES"/*.mp4; do
      [ -e "$item" ] || continue
      MOVIE_LIST="$MOVIE_LIST$item"$'\n'
    done
    if [ -n "$MOVIE_LIST" ]; then
      PLAN_GAMES+=("pal4")
      PLAN_DESTS+=("PAL4/movies")
      PLAN_ITEMS+=("$MOVIE_LIST")
    fi
  fi
fi

for i in "${!PLAN_GAMES[@]}"; do
  dest="${PLAN_DESTS[$i]}"
  while IFS= read -r item; do
    [ -n "$item" ] || continue
    ARGS+=(--copy "$dest" "$item")
  done <<< "${PLAN_ITEMS[$i]}"
done
if [ "$DRY_RUN" = "1" ]; then ARGS+=(--dry-run); fi

"$PYTHON" "${ARGS[@]}"
