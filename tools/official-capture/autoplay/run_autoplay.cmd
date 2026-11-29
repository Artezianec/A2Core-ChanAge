@echo off
setlocal
set ROOT=%~dp0
set PYTHON=C:\Python312\python.exe
if not exist "%PYTHON%" set PYTHON=python
"%PYTHON%" -m pip install -q -r "%ROOT%requirements.txt"
"%PYTHON%" "%ROOT%main.py" --config "%ROOT%config.yaml" %*