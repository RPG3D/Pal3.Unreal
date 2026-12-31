@echo on

:: Auto-detect the .uproject in this directory (cross-project usable).
set "PROJECT_NAME="
for %%F in ("%~dp0*.uproject") do set "PROJECT_NAME=%%~nF"
if not defined PROJECT_NAME (
    echo [ERROR] No .uproject found in %~dp0
    pause
    exit /b 1
)

if not defined UE_ENGINE_ROOT (
    echo Set UE_ENGINE_ROOT to the Unreal installation containing Engine.
    exit /b 1
)
call "%UE_ENGINE_ROOT%\Engine\Build\BatchFiles\GenerateProjectFiles.bat" "%~dp0%PROJECT_NAME%.uproject" -game -engine %*
exit /b %ERRORLEVEL%
