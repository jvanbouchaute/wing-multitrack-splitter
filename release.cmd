@echo off
setlocal
if "%~1"=="" (
    echo Usage:
    echo   release.cmd ^<patch^|minor^|major^|X.Y.Z^> [-Commit] [-Tag] [-Push]
    echo.
    echo Examples:
    echo   release.cmd patch -Commit -Tag
    echo   release.cmd 1.1.0 -Commit -Tag -Push
    exit /b 1
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\bump-version.ps1" %*
