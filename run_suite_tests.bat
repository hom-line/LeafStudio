@echo off
setlocal
cd /d "%~dp0"
chcp 65001 >nul
set "PYTHONUTF8=1"
title Leaf - whole suite tests
rem S1: one entry for the whole suite.  Options: --only dsp^|notes^|notescore^|shell^|studio^|engine^|e2e  --quick  --no-wait  --keep
rem Component locations: suite_components.json.  A missing component is NOT_RUN, never a silent pass.
rem The component folders are never written; every part uses its own throw-away settings folders.
rem The Python launcher by its full path: a very long PATH hides "py" from cmd (S5.0b).
set "PYL=%LOCALAPPDATA%\Programs\Python\Launcher\py.exe"
if not exist "%PYL%" set "PYL=%WINDIR%\py.exe"
if not exist "%PYL%" set "PYL=py"
set "PY=python"
"%PYL%" -3.9 -c "import PIL, fitz, tkinter" >nul 2>nul
if not errorlevel 1 set PY="%PYL%" -3.9
"%PYL%" -3.12 -c "import PIL, fitz, tkinter" >nul 2>nul
if not errorlevel 1 set PY="%PYL%" -3.12
echo Using: %PY%
echo A test_notes window may open briefly during the round trips; please do not use the PC meanwhile.
%PY% tools\run_suite.py %*
set "RESULT=%errorlevel%"
echo.
if "%RESULT%"=="0" (echo SUITE PASS) else (echo SUITE FAIL - see test_reports\run_suite_*.txt)
pause
exit /b %RESULT%
