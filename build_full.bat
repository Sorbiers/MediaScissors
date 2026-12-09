@echo off
setlocal
powershell.exe -NoProfile -File "%~dp0build_dist.ps1" -Full
if errorlevel 1 goto failed

echo.
echo Full production build succeeded: "%~dp0DIST\MediaScissors.exe"
if /I not "%~1"=="--no-pause" pause
exit /b 0

:failed
echo.
echo Full build failed. Review the error above; close MediaScissors or Audio Cutter if it is running from DIST.
if /I not "%~1"=="--no-pause" pause
exit /b 1
