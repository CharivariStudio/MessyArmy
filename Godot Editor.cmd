@echo off
rem Opens the game's Godot editor (#426): double-click it. The first run sets up what's missing, in order, its
rem progress shown in this console:
rem
rem  1. setup.ps1 (the submodules, the .NET SDK, Godot, the first build: a few minutes, once), when no .NET SDK that
rem     global.json accepts is found (.dotnet\ or the system's) or Godot.props' Godot isn't the one in .godot-bin\ (a
rem     fresh clone, or a changed pin);
rem  2. dotnet build Messy.csproj, when the Godot project's Debug assemblies are missing;
rem  3. godot.ps1 --headless --path . --import, twice, when Godot hasn't imported the project's assets yet
rem     (.godot\imported\);
rem
rem then starts the editor through godot.ps1 (its GUI executable, on the repo's .NET) and closes. Later runs only start
rem it. Every PowerShell script runs with -ExecutionPolicy Bypass, so the machine's policy doesn't matter. It opens
rem what's checked out: it never pulls nor switches branches. A step that fails keeps this console open on its error
rem until a key is pressed. Linux: Godot Editor.desktop.
setlocal
cd /d "%~dp0"
set "PS=powershell -NoProfile -ExecutionPolicy Bypass -File"

call :ready
if not errorlevel 1 goto build
echo.
echo == Setup: the submodules, the .NET SDK, Godot and the first build (a few minutes, once)
%PS% setup.ps1
if errorlevel 1 goto failed

:build
if exist ".godot\mono\temp\bin\Debug\Messy.dll" goto import
echo.
echo == Build: the Godot project
set "DOTNET=dotnet"
if exist ".dotnet\dotnet.exe" set "DOTNET=.dotnet\dotnet.exe"
"%DOTNET%" build Messy.csproj
if errorlevel 1 goto failed

:import
if exist ".godot\imported\" goto editor
echo.
echo == Godot's first import of the project's assets
rem Twice: the first loads the GDExtensions only once it has listed them, so FMOD's banks wait for the second, which
rem has its importer.
%PS% godot.ps1 --headless --path . --import
if errorlevel 1 goto failed
%PS% godot.ps1 --headless --path . --import
if errorlevel 1 goto failed

:editor
echo.
echo == Godot's editor
%PS% godot.ps1 -e --path .
if errorlevel 1 goto failed
exit /b 0

:failed
echo.
echo Opening Godot's editor failed: the error is above.
pause
exit /b 1

rem The SDK global.json pins, in .dotnet\ or the system's, and the pinned Godot, the stamp InstallGodot.cs writes
rem holding the pinned archive's hash: errorlevel 0 when all are there.
:ready
if exist ".dotnet\dotnet.exe" (
    ".dotnet\dotnet.exe" --version >nul 2>nul && goto ready_godot
)
where dotnet >nul 2>nul || exit /b 1
dotnet --version >nul 2>nul || exit /b 1
:ready_godot
set "PINNED="
set "EDITOR="
set "INSTALLED="
rem A line of Godot.props, an element on its own line, cut at its angle brackets: the third piece is its value.
for /f "tokens=3 delims=<>" %%v in ('findstr /l /c:"<GodotWindowsSha512>" Godot.props') do set "PINNED=%%v"
for /f "tokens=3 delims=<>" %%v in ('findstr /l /c:"<GodotWindowsEditor>" Godot.props') do set "EDITOR=%%v"
if not defined PINNED exit /b 1
if not defined EDITOR exit /b 1
if not exist ".godot-bin\installed" exit /b 1
for /f "usebackq delims=" %%v in (".godot-bin\installed") do if not defined INSTALLED set "INSTALLED=%%v"
if not "%INSTALLED%"=="%PINNED%" exit /b 1
if not exist ".godot-bin\%EDITOR:/=\%" exit /b 1
exit /b 0
