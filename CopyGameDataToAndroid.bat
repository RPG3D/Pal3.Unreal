@echo off
setlocal
rem Compatibility wrapper; use CopyGameDataToMobile.bat android for the unified entry.
call "%~dp0CopyGameDataToMobile.bat" android %*
set "COPY_RESULT=%ERRORLEVEL%"
if "%~1"=="" pause
exit /b %COPY_RESULT%
