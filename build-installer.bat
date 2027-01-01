@echo off
setlocal enabledelayedexpansion
cd /d "%~dp0"

echo ==================================================
echo   LazyCut — One-Click Release ^& Installer Builder
echo ==================================================
echo.

REM 1. Ensure ffmpeg.exe and ffprobe.exe are in .in\ so users never have to install them
if not exist "bin\ffmpeg.exe" (
    echo [1/4] Fetching FFmpeg and FFprobe into .in\ ...
    powershell -NoProfile -ExecutionPolicy Bypass -File "setup-ffmpeg.ps1"
    if errorlevel 1 (
        echo ERROR: Failed to download FFmpeg. Check your internet connection and retry.
        pause
        exit /b 1
    )
) else (
    echo [1/4] Found bundled FFmpeg and FFprobe in .in)

if not exist "bin\ffprobe.exe" (
    echo ERROR: bin\ffprobe.exe is missing. Run setup-ffmpeg.ps1 first.
    pause
    exit /b 1
)

REM 2. Publish self-contained Windows x64 release with FFmpeg bundled
echo.
echo [2/4] Publishing self-contained release build...
if exist "publish" rmdir /s /q "publish"
dotnet publish "LazyCut.csproj" -c Release -r win-x64 --self-contained true -o "publish"
if errorlevel 1 (
    echo ERROR: dotnet publish failed. Make sure .NET 10 SDK is installed.
    pause
    exit /b 1
)

REM Verify FFmpeg made it into the publish folder
if not exist "publish\bin\ffmpeg.exe" (
    mkdir "publish\bin" 2>nul
    copy /y "bin\ffmpeg.exe" "publish\bin\ffmpeg.exe" >nul
)
if not exist "publish\bin\ffprobe.exe" (
    mkdir "publish\bin" 2>nul
    copy /y "bin\ffprobe.exe" "publish\bin\ffprobe.exe" >nul
)

REM 3. Locate Inno Setup Compiler (ISCC.exe) — auto-install via winget if missing
echo.
echo [3/4] Checking for Inno Setup compiler...
set "ISCC="
if exist "%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if exist "%ProgramFiles%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"
if exist "%LocalAppData%\Programs\Inno Setup 6\ISCC.exe" set "ISCC=%LocalAppData%\Programs\Inno Setup 6\ISCC.exe"

if "!ISCC!"=="" (
    echo Inno Setup 6 not found. Installing via winget...
    winget install --id JRSoftware.InnoSetup -e --silent --accept-package-agreements --accept-source-agreements
    if exist "%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
    if exist "%ProgramFiles%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"
    if exist "%LocalAppData%\Programs\Inno Setup 6\ISCC.exe" set "ISCC=%LocalAppData%\Programs\Inno Setup 6\ISCC.exe"
)

if "!ISCC!"=="" (
    echo.
    echo ERROR: Could not find ISCC.exe. Install Inno Setup 6 from https://jrsoftware.org/isdl.php and double-click build-installer.bat again.
    pause
    exit /b 1
)

REM 4. Compile single-file installer
echo.
echo [4/4] Building LazyCut-Setup-1.0.0.exe ...
if not exist "dist" mkdir "dist"
"!ISCC!" "installer\LazyCut.iss"
if errorlevel 1 (
    echo ERROR: Installer compilation failed.
    pause
    exit /b 1
)

echo.
echo ==================================================
echo   SUCCESS! Installer ready at:
echo   %~dp0dist\LazyCut-Setup-1.0.0.exe
echo ==================================================
explorer "dist"
pause
