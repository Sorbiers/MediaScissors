@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install_gpu.ps1" -Directory "%~dp0"
if errorlevel 1 (echo GPU runtime setup failed. & pause & exit /b 1)
echo GPU runtime setup complete. Restart Audio Cutter.
pause
