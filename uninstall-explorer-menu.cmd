@echo off
setlocal
if exist "%~dp0wing-split.exe" (
    "%~dp0wing-split.exe" uninstall
) else (
    echo wing-split.exe not found.
)
echo.
pause
