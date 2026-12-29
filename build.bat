@echo off
setlocal EnableExtensions
cd /d "%~dp0"

rem MuMuLink one-click build script (ASCII only).
rem   build.bat          compile Debug build
rem   build.bat run      compile and launch
rem   build.bat package  build the self-contained release zip (release\*.zip)

set "EXE=DEV\build\bin\MuMuLink.App\net8.0-windows\MuMuLink.exe"

if /i "%~1"=="package" goto package

rem A running MuMuLink.exe locks the output file, stop it first
taskkill /IM MuMuLink.exe /F >nul 2>nul
timeout /t 1 /nobreak >nul

if exist "DEV\ins\dotnet\dotnet.exe" (
    set "DOTNET=DEV\ins\dotnet\dotnet.exe"
) else (
    where dotnet >nul 2>nul
    if errorlevel 1 (
        echo [ERROR] .NET 8 SDK not found.
        echo         Install it from https://dotnet.microsoft.com/download
        echo         or put a portable SDK in DEV\ins\dotnet\dotnet.exe
        goto fail
    )
    set "DOTNET=dotnet"
)

echo [1/2] Compiling MuMuLink (Debug) ...
"%DOTNET%" build "MuMuLink.sln" -c Debug -v q --nologo
if errorlevel 1 goto fail

echo.
echo [2/2] Build OK: %EXE%
if /i "%~1"=="run" (
    echo Launching MuMuLink ...
    start "" "%EXE%"
    goto done
)

echo.
echo Usage:
echo   build.bat          compile only
echo   build.bat run      compile and launch
echo   build.bat package  make release zip in release\
goto done

:package
if not exist "DEV\tools\make_release.ps1" (
    echo [ERROR] DEV\tools\make_release.ps1 not found.
    echo         Packaging needs the local dev folders: DEV\ins\dotnet,
    echo         DEV\ins\platform-tools and DEV\ins\scrcpy-v5.2.
    goto fail
)
echo [1/1] Making release package ...
powershell -NoProfile -ExecutionPolicy Bypass -File "DEV\tools\make_release.ps1"
if errorlevel 1 goto fail
echo.
echo Release folder: release\
goto done

:fail
echo.
echo [ERROR] Failed.
pause
exit /b 1

:done
echo.
pause
exit /b 0
