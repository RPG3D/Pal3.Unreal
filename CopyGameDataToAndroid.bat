@echo off
setlocal
if /i "%~1"=="--help" goto help
if "%~1"=="/?" goto help
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\CopyGameDataToAndroid.ps1" %*
set "COPY_RESULT=%ERRORLEVEL%"
if "%~1"=="" pause
exit /b %COPY_RESULT%

:help
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\CopyGameDataToAndroid.ps1" -Help
exit /b %ERRORLEVEL%
