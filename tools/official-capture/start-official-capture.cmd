@echo off
setlocal EnableExtensions
REM One-command reference capture (Windows, official server, ban risk accepted).
REM Requires: Python 3.12, Npcap, pip install -r tools\official-capture\requirements.txt
REM Run from repo root; self-elevates for Npcap capture when needed.

set "ROOT=%~dp0..\.."
if "%ROOT:~-1%"=="\" set "ROOT=%ROOT:~0,-1%"
cd /d "%ROOT%"

set "PYTHON=python"
if defined OFFICIAL_CAPTURE_PYTHON set "PYTHON=%OFFICIAL_CAPTURE_PYTHON%"

net session >nul 2>&1
if errorlevel 1 (
  powershell.exe -NoProfile -Command "Start-Process -Verb RunAs -Wait cmd.exe -ArgumentList '/c','\"%~f0\" %*'"
  exit /b !ERRORLEVEL!
)

echo Installing Python deps (idempotent)...
"%PYTHON%" -m pip install -q -r "%ROOT%\tools\official-capture\requirements.txt"
if errorlevel 1 exit /b 1

echo Starting live sniffer in a new window...
start "AION2 sniffer" "%PYTHON%" "%ROOT%\tools\official-capture\live_sniffer.py" %*
timeout /t 3 /nobreak >nul

echo Running scenario (focus game; F12 abort)...
"%PYTHON%" "%ROOT%\tools\official-capture\scenario_runner.py" --scenario "%ROOT%\tools\official-capture\scenario.example.yaml"
exit /b %ERRORLEVEL%