#!/bin/bash
# build-android-mac.sh - Android packaging with editor脳target runtime matrix (Mac)
#
# Verifies host(dotnet runtime in editor) and target(dotnet runtime in APK)
# independence across all four combinations, mirroring the Win11 matrix:
#   A: editor Mono    x target Mono     (current defaults)
#   B: editor Mono    x target CoreCLR  (AndroidEngine.ini DotNetRuntime=CoreCLR)
#   C: editor CoreCLR x target Mono     (DefaultEngine.ini DotNetRuntimeEditor=CoreCLR)
#   D: editor CoreCLR x target CoreCLR
#
# Usage: ./build-android-mac.sh <A|B|C|D>
#
# Per-combo flow (mirrors BuildAndroid.bat):
#   1. write combo ini state (DotNetRuntimeEditor / Android DotNetRuntime)
#   2. Android Game UBT build (UHT/Game glue, native library and receipt)
#   3. RunUAT PackageProjectMobile (publish managed -> Content/Managed/Android)
#   4. Editor UBT build (cook prerequisite; backfills flat Binaries/Managed)
#   5. RunUAT BuildCookRun (cook+pak+stage+archive -> APK)
#
# APK lands in: Packaged/Android-<combo>/
set -euo pipefail

PROJ="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
UPROJECT="$PROJ/PalUnreal.uproject"
ENGINE="${UE_ENGINE_ROOT:-/Users/admin/Documents/Code/UE5.9/Engine}"
if [ -d "$ENGINE/Engine/Build" ]; then ENGINE="$ENGINE/Engine"; fi
UAT="$ENGINE/Build/BatchFiles/RunUAT.sh"
BUILD="$ENGINE/Build/BatchFiles/Mac/Build.sh"
UAT_PROJECT=("-ScriptsForProject=$UPROJECT" "-Project=$UPROJECT" "-ScriptDir=$PROJ" -NoCompile)
EDITOR_OUT="$PROJ/Binaries/Managed/net10.0"
LOGS=/tmp/android-matrix
mkdir -p "$LOGS"

COMBO="${1:-A}"
case "$COMBO" in
  A) EDITOR_RT=Mono;    TARGET_RT=Mono    ;;
  B) EDITOR_RT=Mono;    TARGET_RT=CoreCLR ;;
  C) EDITOR_RT=CoreCLR; TARGET_RT=Mono    ;;
  D) EDITOR_RT=CoreCLR; TARGET_RT=CoreCLR ;;
  *) echo "Usage: $0 <A|B|C|D>"; exit 1 ;;
esac

export ANDROID_HOME="$HOME/Library/Android/sdk"
export NDKROOT="$ANDROID_HOME/ndk/27.2.12479018"
[ -d "$NDKROOT" ] || { echo "NDKROOT missing: $NDKROOT"; exit 1; }

log() { echo "[$(date +%H:%M:%S)] $*"; }

# ---- Step 1: combo ini state -------------------------------------------------
log "Combo $COMBO: editor=$EDITOR_RT target=$TARGET_RT"
source "$PROJ/Tools/managed-runtime-config.sh" Android

# ---- Step 1.5: ABI gate -------------------------------------------------------
# CoreCLR's interpreter rejects calli that need P/Invoke marshalling (string/ref/
# out/bool), and the constraint is identical on 10 and 11. Fail before packaging
# instead of discovering it on device.
if [ -x "$PROJ/Plugins/UnrealSharp/Tools/verify-calli-abi.py" ]; then
  log "Step 1.5: calli ABI gate"
  "$PROJ/Plugins/UnrealSharp/Tools/verify-calli-abi.py" > "$LOGS/calli-gate.log" 2>&1 \
    || { echo "FAIL calli ABI gate (see $LOGS/calli-gate.log)"; tail -20 "$LOGS/calli-gate.log"; exit 1; }
  log "Step 1.5 OK"
fi

# Remove the previous runtime combo before building the receipt that UAT will use.
rm -rf "$PROJ/Binaries/Android" "$PROJ/Saved/StagedBuilds/Android"

# ---- Step 2: Android Game UBT build (UHT/Game glue) --------------------------
log "Step 2: Android Game and UHT/Game glue"
build_mobile_game Android Development \
  > "$LOGS/combo$COMBO-game.log" 2>&1 || { echo "FAIL step 2"; tail -20 "$LOGS/combo$COMBO-game.log"; exit 1; }
log "Step 2 OK"

# ---- Step 3: PackageProjectMobile --------------------------------------------
log "Step 3: PackageProjectMobile"
"$UAT" PackageProjectMobile "${UAT_PROJECT[@]}" -TargetPlatform=Android \
  -TargetArchitecture=arm64 -UETargetType=Game -UEBuildConfig=Development "-UserParams=-p:ShouldUnsetParentConfigurationAndPlatform=false" \
  > "$LOGS/combo$COMBO-package.log" 2>&1 || { echo "FAIL step 3"; tail -20 "$LOGS/combo$COMBO-package.log"; exit 1; }
log "Step 3 OK: $(ls "$PROJ/Content/Managed/Android" | wc -l | tr -d ' ') files in Content/Managed/Android"


# ---- Step 4: Editor UBT build (cook prerequisite) ----------------------------
log "Step 4: Editor UBT build"
"$BUILD" PalUnrealEditor Mac Development -project="$UPROJECT" \
  > "$LOGS/combo$COMBO-editor.log" 2>&1 || { echo "FAIL step 4"; tail -20 "$LOGS/combo$COMBO-editor.log"; exit 1; }
log "Step 4 OK"

log "Step 4.5: prepare Editor glue and managed solution"
"$UAT" BuildUserGlue "${UAT_PROJECT[@]}" -TargetType=Editor -TargetConfiguration=Development -OutputDirectory="$EDITOR_OUT" \
  > "$LOGS/combo$COMBO-editor-managed.log" 2>&1 || { echo "FAIL step 4.5"; tail -20 "$LOGS/combo$COMBO-editor-managed.log"; exit 1; }
"$UAT" BuildUserSolution "${UAT_PROJECT[@]}" -TargetConfiguration=Development -OutputPath="$EDITOR_OUT" \
  >> "$LOGS/combo$COMBO-editor-managed.log" 2>&1 || { echo "FAIL step 4.5"; tail -20 "$LOGS/combo$COMBO-editor-managed.log"; exit 1; }
PAL_UE="$PROJ" pwsh -NoProfile -Command '
  $ErrorActionPreference = "Stop"
  . (Join-Path $env:PAL_UE "Tools/ScriptTools/ManagedUiLoadOrder.ps1")
  Repair-UserLoadOrder (Join-Path $env:PAL_UE "Binaries/Managed/net10.0")
  Repair-UserLoadOrder (Join-Path $env:PAL_UE "Content/Managed/ANDROID")
'
dotnet run --project "$PROJ/Tools/ManagedModules/Tests/ManagedModules.Tests.csproj" -c Release -- --verify Editor Android
log "Step 4.5 OK"

# ---- Step 5: BuildCookRun -> APK ---------------------------------------------
ARCHIVE="$PROJ/Packaged/Android-$COMBO"
rm -rf "$ARCHIVE"; mkdir -p "$ARCHIVE"
log "Step 5: BuildCookRun -> $ARCHIVE"
"$UAT" BuildCookRun -project="$UPROJECT" -SkipBuild -Target=PalUnreal \
  -TargetPlatform=Android -ClientConfig=Development -Cook -Pak -Stage \
  -Archive -package -nocompileuat -archivedirectory="$ARCHIVE" \
  > "$LOGS/combo$COMBO-cook.log" 2>&1 || { echo "FAIL step 5"; tail -30 "$LOGS/combo$COMBO-cook.log"; exit 1; }
log "Step 5 OK"
ls -la "$ARCHIVE"
log "Combo $COMBO COMPLETE"
