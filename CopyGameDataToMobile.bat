@echo off
setlocal
chcp 65001 >nul
rem Unified Android/iOS data copy entry point.
rem Usage: CopyGameDataToMobile.bat ^<android^|ios^> [all^|pal3^|pal3a^|pal4] [options]
rem See "CopyGameDataToMobile.bat --help" for details.

set "SCRIPT=%~dp0tools\CopyGameDataToMobile.ps1"
if not exist "%SCRIPT%" (
  echo [ERROR] Missing "%SCRIPT%".
  exit /b 1
)

where pwsh >nul 2>nul
if not errorlevel 1 (
  pwsh -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT%" %*
) else (
  powershell -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT%" %*
)
exit /b %ERRORLEVEL%
