@echo off
setlocal
powershell.exe -NoProfile -File "%~dp0build_dist.ps1" -Full -StageOnly -PublicPackage -Archive
if errorlevel 1 goto failed
echo Portable archive created in "%~dp0build". Existing DIST and local models were not changed.
if /I not "%~1"=="--no-pause" pause
exit /b 0
:failed
echo Portable build failed. Review the error above.
if /I not "%~1"=="--no-pause" pause
exit /b 1
