@echo off
setlocal
powershell.exe -NoProfile -File "%~dp0build_dist.ps1" -StageOnly -PublicPackage -Archive
if errorlevel 1 goto failed
echo Portable archive created in "%~dp0build". It contains only MediaScissors; install_prerequisites.bat installs the rest. DIST was not changed.
if /I not "%~1"=="--no-pause" pause
exit /b 0
:failed
echo Portable build failed. Review the error above.
if /I not "%~1"=="--no-pause" pause
exit /b 1
