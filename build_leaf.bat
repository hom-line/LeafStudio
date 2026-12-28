@echo off
setlocal
cd /d "%~dp0"
rem The Python launcher by its full path: a very long PATH hides "py" from cmd (S5.0b).
set "PYL=%LOCALAPPDATA%\Programs\Python\Launcher\py.exe"
if not exist "%PYL%" set "PYL=%WINDIR%\py.exe"
if not exist "%PYL%" set "PYL=py"
"%PYL%" -3.12 -c "import sys" >nul 2>nul
if not errorlevel 1 goto launcher
python -c "import sys; sys.exit(sys.version_info[:2] != (3, 12))" >nul 2>nul
if errorlevel 1 (
    echo Python 3.12 was not found.
    exit /b 1
)
python -B tools\make_dist.py %*
exit /b %errorlevel%
:launcher
"%PYL%" -3.12 -B tools\make_dist.py %*
exit /b %errorlevel%
