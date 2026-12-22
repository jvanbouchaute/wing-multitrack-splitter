@echo off
setlocal
if not exist "%~dp0wing-split.exe" (
    call "%~dp0build.cmd"
    if errorlevel 1 pause & exit /b 1
)
"%~dp0wing-split.exe" install
echo.
pause
