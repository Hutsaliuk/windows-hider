@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %*
if errorlevel 1 (
    echo Build failed!
    exit /b %errorlevel%
)
echo Done. Output: bin\Release\WindowsHider.exe
