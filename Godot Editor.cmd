@echo off
rem Opens the game's Godot editor (#426): double-click it. The first run sets up what's missing (setup.ps1: the
rem submodules, the .NET SDK, Godot, the first build, a few minutes, once; the Godot project's build; Godot's first
rem import), its progress shown in this console, then starts the editor on the repo's .NET and closes. Later runs only
rem start it. Setup also adds "Godot (<this folder>)" to the Start menu (#442), which opens the editor with no console,
rem and this console only when something is missing. Messy\Tools\GodotEditor\GodotEditor.ps1 does the work for both,
rem and says each step; it runs with -ExecutionPolicy Bypass, so the machine's policy doesn't matter. It opens what's
rem checked out: it never pulls nor switches branches. A step that fails keeps this console open on its error until a
rem key is pressed. Linux: Godot Editor.desktop.
setlocal
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "Messy\Tools\GodotEditor\GodotEditor.ps1"
if errorlevel 1 goto failed
exit /b 0

:failed
echo.
echo Opening Godot's editor failed: the error is above.
pause
exit /b 1
