@echo off
rem S4.0: build and start Leaf Studio (one window; S6.20: was DuplexScanPDF.exe). Development only; the Tk version is unchanged.
setlocal
cd /d "%~dp0"
set AVALONIA_TELEMETRY_OPTOUT=1
dotnet build app\Shell.Desktop\Shell.Desktop.csproj -c Release -nologo -v q
if errorlevel 1 (
    echo Build failed.
    pause
    exit /b 1
)
start "" "app\Shell.Desktop\bin\Release\net10.0\Leaf Studio.exe"
