@echo off
setlocal
cd /d "%~dp0"

echo ================================================
echo   PKHeX Boundless B2 - Windows x64 Build
echo ================================================
echo.

where dotnet >nul 2>nul
if errorlevel 1 (
    echo ERROR: .NET SDK not found.
    echo Install .NET 10 SDK:
    echo https://dotnet.microsoft.com/download/dotnet/10.0
    pause
    exit /b 1
)

echo Checking .NET SDK...
dotnet --list-sdks
echo.

echo Building PKHeX Boundless B2...
dotnet publish "PKHeX.WinForms\PKHeX.WinForms.csproj" ^
    -c Release ^
    -r win-x64 ^
    --self-contained true ^
    -p:PublishSingleFile=true ^
    -p:IncludeNativeLibrariesForSelfExtract=true ^
    -p:PublishTrimmed=false ^
    -o "%~dp0publish"

if errorlevel 1 (
    echo.
    echo BUILD FAILED!
    pause
    exit /b 1
)

echo.
echo ================================================
echo BUILD SUCCESSFUL!
echo EXE: publish\PKHeX.exe
echo ================================================
pause
endlocal
