@echo off
setlocal
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo ERROR: Built-in Windows C# compiler not found at "%CSC%".
    exit /b 1
)

REM Clean up any unlocked backup binaries, and rotate running exe safely if open
for %%F in ("%~dp0wing-split.old*.exe") do del /f /q "%%F" >nul 2>&1
if exist "%~dp0wing-split.exe" (
    del /f /q "%~dp0wing-split.exe" >nul 2>&1
    if exist "%~dp0wing-split.exe" move /y "%~dp0wing-split.exe" "%~dp0wing-split.old_%RANDOM%.exe" >nul 2>&1
)

echo [1/2] Compiling wing-split.exe (64-bit native Windows CLI)...
"%CSC%" /nologo /optimize+ /platform:x64 /target:exe /win32icon:"%~dp0assets\wing-split.ico" /r:System.Windows.Forms.dll /out:"%~dp0wing-split.exe" "%~dp0src\*.cs"
if errorlevel 1 (
    echo Build FAILED on wing-split.exe.
    exit /b 1
)

if not exist "%~dp0dist" mkdir "%~dp0dist"

echo [2/2] Packaging single-file installer dist\WingMultitrackSplitter-Setup.exe...
"%CSC%" /nologo /optimize+ /platform:x64 /target:winexe ^
    /win32icon:"%~dp0assets\wing-split.ico" ^
    /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
    /resource:"%~dp0wing-split.exe",wing-split.exe ^
    /resource:"%~dp0README.md",README.md ^
    /resource:"%~dp0assets\wing-split.ico",wing-split.ico ^
    /out:"%~dp0dist\WingMultitrackSplitter-Setup.exe" ^
    "%~dp0installer\InstallerProgram.cs"
if errorlevel 1 (
    echo Build FAILED on WingMultitrackSplitter-Setup.exe.
    exit /b 1
)

echo.
echo Build succeeded:
echo   CLI Binary : "%~dp0wing-split.exe"
echo   Installer  : "%~dp0dist\WingMultitrackSplitter-Setup.exe"
