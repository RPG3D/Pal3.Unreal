@echo off
setlocal DisableDelayedExpansion

rem ============================================================================
rem BuildAndroid.bat - One-shot Android packaging (runtime from the platform settings)
rem
rem Usage:
rem   BuildAndroid.bat [Config] [--skip-editor] [--clean]
rem
rem   Config        - Development (default), Test, Shipping, Debug
rem   --skip-editor - Reuse an existing native Win64 Editor for Cook
rem   --clean       - Force Game UHT and refresh Editor bindings
rem
rem   1. Build Android Game once for UHT/Game glue, the .so and the target receipt.
rem   2. Publish Android assemblies and the selected runtime BCL.
rem   3. Prepare the Win64 Editor and its separate managed output for Cook.
rem   4. Cook, stage and package the existing Android build with UAT.
rem
rem Requires: Visual Studio, Android NDK r28 (UE 5.9 minimum), .NET 10 SDK
rem ============================================================================

set "PROJ_DIR=%~dp0"
set "PROJ_DIR=%PROJ_DIR:~0,-1%"
set "PROJ_FILE=%PROJ_DIR%\PalUnreal.uproject"

rem Ensure dotnet is found even when this script is launched from Git Bash,
rem which rewrites PATH entries without the trailing backslash that
rem UnrealSharp's GetDotNetDirectory() matches against ("Program Files\dotnet\").
set "DOTNET_DISABLE_BUILD_SERVERS=1"
set "PLUGIN_DIR=%PROJ_DIR%\Plugins\UnrealSharp"

rem Run Build.bat/RunUAT.bat on the system .NET. UAT's internal UBT launch
rem ignores this variable and still uses the engine's bundled .NET 10, which
rem cannot load this project's .NET 11 rules. Build through Build.bat and
rem pass -SkipBuild to BuildCookRun.
set "UE_USE_SYSTEM_DOTNET=1"

rem PackageProjectMobile publishes application assemblies independently of the runtime.
rem PackageProjectMobile copies the SDK BCL. UBT links the native runtime.
set UAT_PROJECT=-ScriptsForProject="%PROJ_FILE%" -Project="%PROJ_FILE%" -ScriptDir="%PROJ_DIR%" -NoCompile


rem The plugin pins .NET 10 through Managed/global.json.
set "PATH=C:\Program Files\dotnet\;%PATH%"

rem -- Config --
set "BUILD_CONFIG=Development"
set "SKIP_EDITOR=0"
set "CLEAN_UHT=0"

:parse_args
if "%~1"=="" goto :find_engine
for %%C in (Development Test Shipping Debug) do if /i "%~1"=="%%C" (
    set "BUILD_CONFIG=%%C"
    shift
    goto :parse_args
)
if /i "%~1"=="--skip-editor" (
    set "SKIP_EDITOR=1"
) else if /i "%~1"=="--clean" (
    set "CLEAN_UHT=1"
) else (
    echo [ERROR] Expected Development, Test, Shipping, Debug, --skip-editor or --clean
    exit /b 1
)
shift
goto :parse_args

rem -- Engine path (from registry, matches .uproject EngineAssociation) --
:find_engine
set "ENGINE_GUID="
for /f "tokens=2 delims=:, " %%A in ('findstr /i "EngineAssociation" "%PROJ_FILE%"') do set "ENGINE_GUID=%%~A"
if "%ENGINE_GUID%"=="" set "ENGINE_GUID={8A76C2A2-4968-00D2-732B-03A4200B8146}"
if defined UE_ENGINE_ROOT (
    set "ENGINE=%UE_ENGINE_ROOT%"
    goto :ue_selected
)
for /f "tokens=2,*" %%a in ('reg query "HKCU\Software\Epic Games\Unreal Engine\Builds" /v "%ENGINE_GUID%" 2^>nul ^| C:\Windows\System32\find.exe "REG_SZ"') do set "ENGINE=%%b"
:ue_selected
if "%ENGINE%"=="" (
    echo [ERROR] Cannot find UE5 engine for GUID %ENGINE_GUID%
    exit /b 1
)
echo [INFO] Engine: %ENGINE%
echo [INFO] Config: %BUILD_CONFIG%

rem -- Android toolchain --
if not defined ANDROID_HOME set "ANDROID_HOME=%LOCALAPPDATA%\Android\Sdk"
if not defined ANDROID_NDK_ROOT set "ANDROID_NDK_ROOT=%ANDROID_HOME%\ndk\28.0.13004108"
set "NDKROOT=%ANDROID_NDK_ROOT%"
set "UAT=%ENGINE%\Engine\Build\BatchFiles\RunUAT.bat"
set "BUILD=%ENGINE%\Engine\Build\BatchFiles\Build.bat"

rem ============================================================================
rem Game glue is shared across platforms, but UBT tracks headers per target.
rem Only force UHT on a switch or missing output. Forcing it on every run can
rem invalidate native generated code and relink the entire Android library.
rem ============================================================================
echo.
echo ==============================================================
echo [Step 1/4] Building Android Game and generating UHT/Game glue...
echo ==============================================================
set "GAME_GLUE=%PROJ_DIR%\Intermediate\UnrealSharp\UHT\Game"
set "GLUE_KEY=Android-arm64-%BUILD_CONFIG%"
set "UHT_ARGS=-ForceHeaderGeneration"
if "%CLEAN_UHT%"=="0" if exist "%GAME_GLUE%\PalUnreal\PalUnreal.csproj" (
    findstr /i /x /l /c:"%GLUE_KEY%" "%GAME_GLUE%\LastBuildTarget.txt" >nul 2>nul && set "UHT_ARGS="
)
call "%BUILD%" PalUnreal Android %BUILD_CONFIG% -Project="%PROJ_FILE%" -WaitMutex -SkipDeploy %UHT_ARGS%
if errorlevel 1 (
    echo [FAIL] Step 1 - Android Game build failed
    exit /b 1
)
if not exist "%GAME_GLUE%\PalUnreal\PalUnreal.csproj" (
    echo [FAIL] Android UHT did not generate PalUnreal glue.
    exit /b 1
)
if defined UHT_ARGS >"%GAME_GLUE%\LastBuildTarget.txt" echo %GLUE_KEY%
echo [ OK ] Step 1 complete.

rem ============================================================================
rem Step 2 - Publish managed DLLs to Content/Managed/Android
rem ============================================================================
echo.
echo ==============================================================
echo [Step 2/4] Publishing complete managed bundle...
echo ==============================================================
if exist "%PROJ_DIR%\Intermediate\ScriptModules.UBT\UnrealSharp.Automation.json" (
    if not exist "%PROJ_DIR%\Intermediate\ScriptModules" mkdir "%PROJ_DIR%\Intermediate\ScriptModules"
    copy /Y "%PROJ_DIR%\Intermediate\ScriptModules.UBT\UnrealSharp.Automation.json" "%PROJ_DIR%\Intermediate\ScriptModules\" >nul
    if errorlevel 1 exit /b 1
)
call "%UAT%" PackageProjectMobile %UAT_PROJECT% -TargetPlatform=Android -TargetArchitecture=arm64 -UETargetType=Game -UEBuildConfig=%BUILD_CONFIG% "-UserParams=-p:ShouldUnsetParentConfigurationAndPlatform=false"
if %ERRORLEVEL% neq 0 (
    echo [FAIL] Step 2 - PackageProjectMobile failed
    exit /b 1
)
echo [ OK ] Step 2 complete.

rem ============================================================================
rem Step 3 - Build Editor (fill flat Binaries/Managed/<tfm> for cook)
rem ============================================================================
if "%SKIP_EDITOR%"=="1" (
    echo [SKIP] Native Editor build skipped via --skip-editor
    goto :step3
)

if "%CLEAN_UHT%"=="1" (
    echo [CLEAN] Deleting UHT headers to force BuildBindings...
    rmdir /s /q "%PLUGIN_DIR%\Intermediate\Build\Win64\UnrealEditor\Inc\UnrealSharpCore\UHT" 2>nul
)

echo.
echo ==============================================================
echo [Step 3/4] Building Win64 Editor for Cook...
echo ==============================================================
call "%BUILD%" PalUnrealEditor Win64 Development -Project="%PROJ_FILE%" -WaitMutex
if %ERRORLEVEL% neq 0 (
    echo [FAIL] Step 3 - Editor build failed
    exit /b 1
)

rem ============================================================================
rem Prepare and verify both managed outputs before staging.
rem ============================================================================
:step3
rem Prepare existing Editor bindings even when the native Editor build was skipped.
set "EDITOR_OUT=%PROJ_DIR%\Binaries\Managed\net10.0"
call "%UAT%" BuildUserGlue %UAT_PROJECT% -TargetType=Editor -TargetConfiguration=Development -OutputDirectory="%EDITOR_OUT%"
if errorlevel 1 exit /b 1
call "%UAT%" BuildUserSolution %UAT_PROJECT% -TargetConfiguration=Development -OutputPath="%EDITOR_OUT%"
if %ERRORLEVEL% neq 0 (
    echo [FAIL] Editor glue and managed solution prerequisite failed
    exit /b 1
)
echo.
echo ==============================================================
echo Verifying Editor and Android managed output...
pwsh -NoProfile -ExecutionPolicy Bypass -Command "$ErrorActionPreference='Stop'; . (Join-Path $env:PROJ_DIR 'Tools/ScriptTools/ManagedUiLoadOrder.ps1'); Repair-UserLoadOrder $env:EDITOR_OUT; Repair-UserLoadOrder (Join-Path $env:PROJ_DIR 'Content/Managed/Android')"
if errorlevel 1 exit /b 1
dotnet run --project "%PROJ_DIR%\Tools\ManagedModules\Tests\ManagedModules.Tests.csproj" -c Release -- --verify Editor Android
if errorlevel 1 exit /b 1
echo [ OK ] Step 3 complete.

rem PackageProjectMobile already chose the BCL for the target backend.
if not exist "%PROJ_DIR%\Content\Managed\Android\System.Private.CoreLib.dll" (
    echo [FAIL] Missing Android BCL after managed publish
    exit /b 1
)

echo.
echo ==============================================================
echo [Step 4/4] Packaging APK using the existing Android Game build...
echo ==============================================================
call "%UAT%" BuildCookRun -project="%PROJ_FILE%" -NoCompile -SkipBuild -Target=PalUnreal -TargetPlatform=Android -ClientConfig=%BUILD_CONFIG% -Cook -Pak -Stage -Archive -package -nocompileuat
if %ERRORLEVEL% neq 0 (
    echo [FAIL] Step 4 - BuildCookRun failed
    exit /b 1
)
echo [ OK ] Step 4 complete.

rem ============================================================================
rem Verify
rem ============================================================================
echo.
echo ==============================================================
echo BUILD SUCCESSFUL
echo ==============================================================
set "APK=PalUnreal-Android-%BUILD_CONFIG%-arm64.apk"
if /i "%BUILD_CONFIG%"=="Development" set "APK=PalUnreal-arm64.apk"
if exist "%PROJ_DIR%\Binaries\Android\%APK%" (
    echo APK: Binaries\Android\%APK%
    for %%f in ("%PROJ_DIR%\Binaries\Android\%APK%") do echo Size: %%~zf bytes
)
echo.
exit /b 0
