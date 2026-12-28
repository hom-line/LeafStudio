@echo off
setlocal
cd /d "%~dp0"
chcp 65001 >nul
set "PYTHONUTF8=1"
title Leaf - manual acceptance (isolated, your real data is not used)
rem S5.0b: build Release, make evidence\MANUAL\<time>\ (samples, checklist, isolated folders), open Leaf.
rem After Leaf closes: checks that your real folders and the samples did not change (AFTER_CHECK.txt).
rem The Python launcher by its full path: a very long PATH hides "py" from cmd.
set "PYL=%LOCALAPPDATA%\Programs\Python\Launcher\py.exe"
if not exist "%PYL%" set "PYL=%WINDIR%\py.exe"
if not exist "%PYL%" set "PYL=py"
"%PYL%" -3.12 -c "import fitz, PIL" >nul 2>nul
if errorlevel 1 (
    echo Python 3.12 with PyMuPDF and Pillow was not found.
    echo Tried: %PYL%
    pause
    exit /b 1
)
"%PYL%" -3.12 -B tools\make_manual_kit.py %*
set "RESULT=%errorlevel%"
echo.
if "%RESULT%"=="0" (echo AUTO CHECK PASS - fill in CHECKLIST_zh_TW.md) else (echo AUTO CHECK FAIL or build failed - see above)
pause
exit /b %RESULT%
