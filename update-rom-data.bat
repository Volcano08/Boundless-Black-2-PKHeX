@echo off
setlocal
cd /d "%~dp0"

rem ------------------------------------------------------------------------------------------------------
rem  Re-reads a Boundless Black 2 ROM and rewrites the data files PKHeX uses for it (moves and their types,
rem  items and their icons, the icons of the Pokemon, species, forms, learnsets, locations). Run this when a new
rem  ROM version comes out, then run build-windows.bat again. No source code has to be changed.
rem  It also writes icon-check.png, a picture of every Pokemon icon it found, to look over the result.
rem
rem  Usage:  update-rom-data.bat "C:\path\to\Boundless_Black_2.nds"
rem          (if the ROM came in parts:  copy /b part1+part2 Boundless_Black_2.nds  first)
rem  Needs Python 3 (https://www.python.org/downloads/) on the PATH; nothing else is installed.
rem ------------------------------------------------------------------------------------------------------

if "%~1"=="" (
    echo Usage: update-rom-data.bat "path\to\Boundless_Black_2.nds"
    pause
    exit /b 1
)
if not exist "%~1" (
    echo ERROR: ROM file not found: %~1
    pause
    exit /b 1
)

where python >nul 2>nul
if errorlevel 1 (
    echo ERROR: Python 3 was not found on the PATH.
    echo Install it from https://www.python.org/downloads/ and tick "Add python.exe to PATH".
    pause
    exit /b 1
)

python "PKHeX.BoundlessTool\DataGeneration\extract_rom_data.py" --rom "%~1" --pkhex "." --icon-sheet "icon-check.png"
if errorlevel 1 (
    echo.
    echo EXTRACTION FAILED!
    pause
    exit /b 1
)

echo.
echo Done. Open icon-check.png to look at the Pokemon icons that were found, then run build-windows.bat
echo to rebuild PKHeX with the new data.
pause
endlocal
