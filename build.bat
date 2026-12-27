@echo off
setlocal EnableExtensions
cd /d "%~dp0"
title Rennart TrackRoom - Build
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1

echo [1/5] Checking .NET SDK...
where dotnet >nul 2>nul
if errorlevel 1 (
    echo ERROR: dotnet was not found in PATH.
    echo Install the .NET 10 SDK and open a new Command Prompt.
    pause
    exit /b 1
)
dotnet --version
if errorlevel 1 exit /b 1
for /f "delims=. tokens=1" %%V in ('dotnet --version') do set DOTNET_MAJOR=%%V
if not "%DOTNET_MAJOR%"=="10" (
    echo ERROR: This project requires the .NET 10 SDK. Current default SDK is different.
    echo If several SDKs are installed, ensure that dotnet --version reports 10.x.
    pause
    exit /b 1
)

echo.
echo [2/5] Restoring NuGet packages...
dotnet restore Rennart.TrackRoom.slnx
if errorlevel 1 goto :failed

echo.
echo [3/5] Building Release...
dotnet build Rennart.TrackRoom.slnx -c Release --no-restore -m:1
if errorlevel 1 goto :failed

echo.
echo [4/5] Running tests...
dotnet test tests\Rennart.TrackRoom.Tests\Rennart.TrackRoom.Tests.csproj -c Release --no-build --no-restore -m:1
if errorlevel 1 goto :failed

echo.
echo [5/5] Publishing Windows x64 application...
if exist "artifacts\TrackRoom" rmdir /s /q "artifacts\TrackRoom"
mkdir "artifacts\TrackRoom\data\fonts"
dotnet publish src\Rennart.TrackRoom.Desktop\Rennart.TrackRoom.Desktop.csproj -c Release --no-build --no-restore -o artifacts\TrackRoom\data
if errorlevel 1 goto :failed
dotnet publish src\Rennart.TrackRoom.Launcher\Rennart.TrackRoom.Launcher.csproj -c Release --no-build --no-restore -o artifacts\TrackRoom
if errorlevel 1 goto :failed
rem Native debug symbols are not needed to run the Release application.
del /q "artifacts\TrackRoom\*.pdb" >nul 2>nul
del /q "artifacts\TrackRoom\data\*.pdb" >nul 2>nul

echo.
echo BUILD SUCCEEDED.
echo Run: %CD%\artifacts\TrackRoom\Rennart.TrackRoom.exe
echo Optional fonts: %CD%\artifacts\TrackRoom\data\fonts
echo SVG icons: %CD%\artifacts\TrackRoom\data\svg
echo The .NET 10 Desktop Runtime must be installed on the target PC.
pause
exit /b 0

:failed
echo.
echo BUILD FAILED. Review the messages above.
pause
exit /b 1
