#!/bin/bash
# Unified Android/iOS game-data copy entry point for macOS.
#
# With no platform argument, copies to every connected Android/iOS device.
# Android uses adb and the same size-only incremental sync as Windows. iOS
# copies into the app's Documents container via pymobiledevice3 and also skips
# files whose remote size already matches.
set -euo pipefail
shopt -s nocasematch

PROJ="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

usage() {
  cat <<'EOF'
CopyGameDataToMobile.sh [android|ios|both] [all|pal3|pal3a|pal4] [options]

  (no platform)  Copy to every connected device: Android and iOS.
  android        Copy to /sdcard/Download/PAL3, PAL3A, PAL4/gamedata
                 (incremental size-based sync, uses adb).
  ios            Copy to the app's Documents/PAL3, PAL3A, PAL4/gamedata
                 (incremental size-based sync, uses pymobiledevice3).
                 Then open Data Folder in SharpDemo, choose the shared folder
                 under Files > On My iPad and tap Import App Data.
  both           All connected devices; platforms without usable tools or devices are skipped.

Examples:
  ./CopyGameDataToMobile.sh
  ./CopyGameDataToMobile.sh all
  ./CopyGameDataToMobile.sh --dry-run
  ./CopyGameDataToMobile.sh android all
  ./CopyGameDataToMobile.sh ios pal4

Use "android --help" or "ios --help" for platform-specific options.
--serial/--adb go to Android and --udid goes to iOS automatically.
EOF
}

TARGET="both"
if [ $# -gt 0 ]; then
  case "$1" in
    -h|--help)
      usage
      exit 0
      ;;
    android|ios|both)
      TARGET="$(printf '%s' "$1" | tr '[:upper:]' '[:lower:]')"
      shift
      ;;
    all|pal3|pal3a|pal4)
      TARGET="both"
      ;;
    -*)
      TARGET="both"
      ;;
    *)
      echo "Unknown target '$1'. Use android, ios, both, or omit it." >&2
      usage
      exit 1
      ;;
  esac
fi

PYTHON="${PYTHON:-python3}"
if [ "$TARGET" = "android" ] || [ "$TARGET" = "both" ]; then
  PYTHON="$(command -v "$PYTHON" || true)"
  if [ "$TARGET" = "android" ] && [ -z "$PYTHON" ]; then
    echo "Python 3 not found; set PYTHON or install python3." >&2
    exit 1
  fi
fi

split_both_args() {
  COMMON=()
  ANDROID_EXTRA=()
  IOS_EXTRA=()
  while [ $# -gt 0 ]; do
    case "$1" in
      --serial|--adb)
        ANDROID_EXTRA+=("$1")
        if [ $# -ge 2 ]; then
          ANDROID_EXTRA+=("$2")
          shift 2
        else
          shift
        fi
        ;;
      --udid)
        IOS_EXTRA+=("$1")
        if [ $# -ge 2 ]; then
          IOS_EXTRA+=("$2")
          shift 2
        else
          shift
        fi
        ;;
      --serial=*|--adb=*) ANDROID_EXTRA+=("$1"); shift ;;
      --udid=*) IOS_EXTRA+=("$1"); shift ;;
      *) COMMON+=("$1"); shift ;;
    esac
  done
}

case "$TARGET" in
  android)
    exec "$PYTHON" "$PROJ/tools/CopyGameDataToAndroid.py" "$@"
    ;;
  ios)
    exec "$PROJ/tools/CopyGameDataToIOS.sh" "$@"
    ;;
  both)
    split_both_args "$@"
    android_status=2
    ios_status=0
    if [ -n "$PYTHON" ]; then
      android_status=0
      "$PYTHON" "$PROJ/tools/CopyGameDataToAndroid.py" \
        ${COMMON[@]+"${COMMON[@]}"} ${ANDROID_EXTRA[@]+"${ANDROID_EXTRA[@]}"} --if-available --all-devices || android_status=$?
    else
      echo "Android: Python 3 not found, skipped."
    fi
    "$PROJ/tools/CopyGameDataToIOS.sh" \
      ${COMMON[@]+"${COMMON[@]}"} ${IOS_EXTRA[@]+"${IOS_EXTRA[@]}"} --if-available --all-devices || ios_status=$?

    if [ "$android_status" -ne 0 ] && [ "$android_status" -ne 2 ]; then
      exit 1
    fi
    if [ "$ios_status" -ne 0 ] && [ "$ios_status" -ne 2 ]; then
      exit 1
    fi
    if [ "$android_status" -eq 0 ] || [ "$ios_status" -eq 0 ]; then
      exit 0
    fi
    echo "No connected Android or iOS device." >&2
    exit 1
    ;;
esac
