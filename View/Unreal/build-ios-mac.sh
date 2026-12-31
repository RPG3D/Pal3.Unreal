#!/bin/bash
# build-ios-mac.sh - iOS device packaging with editor runtime matrix (Mac)
#
# Companion of build-android-mac.sh. Target runtime is Mono only for now
# (iOS CoreCLR rides the dotnet-11 line and is handled separately), so the
# matrix here is: editor Mono or CoreCLR x iOS target Mono.
#
# Usage: ./build-ios-mac.sh <editorRuntime> [targetRuntime]
#   editorRuntime: Mono (default) | CoreCLR
#   targetRuntime: Mono (default) | CoreCLR  (IOSEngine.ini DotNetRuntime)
#
# Output lands in: Packaged/IOS-<editorRuntime>-<targetRuntime>/
set -euo pipefail

PROJ="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
UPROJECT="$PROJ/PalUnreal.uproject"
ENGINE="${UE_ENGINE_ROOT:-/Users/admin/Documents/Code/UE5.9/Engine}"
if [ -d "$ENGINE/Engine/Build" ]; then ENGINE="$ENGINE/Engine"; fi
UAT="$ENGINE/Build/BatchFiles/RunUAT.sh"
BUILD="$ENGINE/Build/BatchFiles/Mac/Build.sh"
UAT_PROJECT=("-ScriptsForProject=$UPROJECT" "-Project=$UPROJECT" "-ScriptDir=$PROJ" -NoCompile)
EDITOR_OUT="$PROJ/Binaries/Managed/net10.0"
LOGS=/tmp/ios-matrix
mkdir -p "$LOGS"

EDITOR_RT="${1:-Mono}"
TARGET_RT="${2:-Mono}"
case "$EDITOR_RT" in Mono|CoreCLR) ;; *) echo "Usage: $0 <Mono|CoreCLR> [Mono|CoreCLR]"; exit 1 ;; esac
case "$TARGET_RT" in Mono|CoreCLR) ;; *) echo "Usage: $0 <Mono|CoreCLR> [Mono|CoreCLR]"; exit 1 ;; esac

log() { echo "[$(date +%H:%M:%S)] $*"; }

# ---- Step 1: editor runtime ini ----------------------------------------------
log "iOS combo: editor=$EDITOR_RT target=$TARGET_RT"
source "$PROJ/Tools/managed-runtime-config.sh" IOS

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

# Drop the previous combo's frameworks before building the new binary and receipt.
rm -rf "$PROJ/Binaries/IOS" "$PROJ/Saved/StagedBuilds/IOS"

# ---- Step 2: iOS device Game UBT build --------------------------------------
log "Step 2: iOS Game and UHT/Game glue"
build_mobile_game IOS Development \
  > "$LOGS/ios-$EDITOR_RT-$TARGET_RT-game.log" 2>&1 || { echo "FAIL step 2"; tail -20 "$LOGS/ios-$EDITOR_RT-$TARGET_RT-game.log"; exit 1; }
log "Step 2 OK"

# ---- Step 3: PackageProjectMobile (IOS) ---------------------------------------
log "Step 3: PackageProjectMobile -TargetPlatform=IOS"
"$UAT" PackageProjectMobile "${UAT_PROJECT[@]}" -TargetPlatform=IOS \
  -TargetArchitecture=arm64 -UETargetType=Game -UEBuildConfig=Development "-UserParams=-p:ShouldUnsetParentConfigurationAndPlatform=false" \
  > "$LOGS/ios-$EDITOR_RT-$TARGET_RT-package.log" 2>&1 || { echo "FAIL step 3"; tail -20 "$LOGS/ios-$EDITOR_RT-$TARGET_RT-package.log"; exit 1; }
log "Step 3 OK: $(ls "$PROJ/Content/Managed/IOS" | wc -l | tr -d ' ') files in Content/Managed/IOS"


# ---- Step 4: Editor UBT build --------------------------------------------------
log "Step 4: Editor UBT build"
"$BUILD" PalUnrealEditor Mac Development -project="$UPROJECT" \
  > "$LOGS/ios-$EDITOR_RT-$TARGET_RT-editor.log" 2>&1 || { echo "FAIL step 4"; tail -20 "$LOGS/ios-$EDITOR_RT-$TARGET_RT-editor.log"; exit 1; }
log "Step 4 OK"

log "Step 4.5: prepare Editor glue and managed solution"
"$UAT" BuildUserGlue "${UAT_PROJECT[@]}" -TargetType=Editor -TargetConfiguration=Development -OutputDirectory="$EDITOR_OUT" \
  > "$LOGS/ios-$EDITOR_RT-$TARGET_RT-editor-managed.log" 2>&1 || { echo "FAIL step 4.5"; tail -20 "$LOGS/ios-$EDITOR_RT-$TARGET_RT-editor-managed.log"; exit 1; }
"$UAT" BuildUserSolution "${UAT_PROJECT[@]}" -TargetConfiguration=Development -OutputPath="$EDITOR_OUT" \
  >> "$LOGS/ios-$EDITOR_RT-$TARGET_RT-editor-managed.log" 2>&1 || { echo "FAIL step 4.5"; tail -20 "$LOGS/ios-$EDITOR_RT-$TARGET_RT-editor-managed.log"; exit 1; }
PAL_UE="$PROJ" pwsh -NoProfile -Command '
  $ErrorActionPreference = "Stop"
  . (Join-Path $env:PAL_UE "Tools/ScriptTools/ManagedUiLoadOrder.ps1")
  Repair-UserLoadOrder (Join-Path $env:PAL_UE "Binaries/Managed/net10.0")
  Repair-UserLoadOrder (Join-Path $env:PAL_UE "Content/Managed/IOS")
'
dotnet run --project "$PROJ/Tools/ManagedModules/Tests/ManagedModules.Tests.csproj" -c Release -- --verify Editor IOS
log "Step 4.5 OK"

# ---- Step 5: BuildCookRun -> .app ----------------------------------------------
ARCHIVE="$PROJ/Packaged/IOS-$EDITOR_RT-$TARGET_RT"
rm -rf "$ARCHIVE"; mkdir -p "$ARCHIVE"
log "Step 5: BuildCookRun -> $ARCHIVE"
"$UAT" BuildCookRun -project="$UPROJECT" -SkipBuild -Target=PalUnreal \
  -TargetPlatform=IOS -architecture=arm64 -ClientConfig=Development -Cook -Pak -Stage \
  -Archive -package -nocompileuat -archivedirectory="$ARCHIVE" \
  > "$LOGS/ios-$EDITOR_RT-$TARGET_RT-cook.log" 2>&1 || { echo "FAIL step 5"; tail -30 "$LOGS/ios-$EDITOR_RT-$TARGET_RT-cook.log"; exit 1; }
log "Step 5 OK"
ls -la "$ARCHIVE" | head -6
log "iOS combo editor=$EDITOR_RT target=$TARGET_RT COMPLETE"
