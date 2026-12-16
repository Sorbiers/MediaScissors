@echo off
setlocal
rem Installs .NET, FFmpeg, Python, llama.cpp and the speech model beside MediaScissors.exe.
rem Add --gpu to also install the optional NVIDIA CUDA runtime.
set ARGS=
if /I "%~1"=="--gpu" set ARGS=-Gpu
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install_prerequisites.ps1" %ARGS%
set RESULT=%ERRORLEVEL%
pause
exit /b %RESULT%
