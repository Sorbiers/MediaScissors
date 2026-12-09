@echo off
setlocal
powershell.exe -NoProfile -File "%~dp0build_dist.ps1"
if errorlevel 1 goto failed

echo.
echo Build succeeded: "%~dp0DIST\MediaScissors.exe"
if /I not "%~1"=="--no-pause" pause
exit /b 0

:failed
echo.
echo Build failed. Close MediaScissors or Audio Cutter if it is running from DIST and try again.
if /I not "%~1"=="--no-pause" pause
exit /b 1
