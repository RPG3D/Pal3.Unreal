@echo off
setlocal
rem Compatibility wrapper; use CopyGameDataToMobile.bat ios for the unified entry.
call "%~dp0CopyGameDataToMobile.bat" ios %*
exit /b %ERRORLEVEL%
