#!/usr/bin/env bash
# Opens the game's Godot editor (#426). Double-click `Godot Editor.desktop` beside it, or the app menu's "Messy: Godot
# editor" that setup.sh installs (GNOME Files runs no .desktop file outside the desktop folder), or run this from a
# terminal. The first run sets up what's missing, in order, its progress shown:
#
#  1. ./setup.sh (the submodules, the .NET SDK, Godot, the first build: a few minutes, once), when no .NET SDK that
#     global.json accepts is found (.dotnet/ or the system's) or Godot.props' Godot isn't the one in .godot-bin/ (a
#     fresh clone, or a changed pin);
#  2. `dotnet build MessyArmy/MessyArmy.csproj`, when the Godot project's Debug assemblies are missing;
#  3. `./godot --headless --path MessyArmy --import`, twice, when Godot hasn't imported the project's assets yet
#     (MessyArmy/.godot/imported/);
#
# then starts the editor on its own (its output in artifacts/godot-editor.log) and returns, so its terminal closes.
# Later runs only start it. It opens what's checked out: it never pulls nor switches branches. A step that fails keeps
# the terminal open on its error until a key is pressed. Windows: `Godot Editor.cmd`.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$root"

step() { printf '\n\033[1m== %s\033[0m\n' "$1"; }
failed() {
    printf '\n\033[31m%s\033[0m\n' "$1" >&2
    read -rsn 1 -p "Press a key to close." || true
    echo
    exit 1
}

# Godot.props' value for this name.
pinned() { sed -n "s:.*<$1>\(.*\)</$1>.*:\1:p" Godot.props; }

# The SDK global.json pins, in .dotnet/ or the system's, and the pinned Godot, the stamp InstallGodot.cs writes holding
# the pinned archive's hash.
ready() {
    if [[ -x .dotnet/dotnet ]] && .dotnet/dotnet --version > /dev/null 2>&1; then
        :
    elif ! { command -v dotnet > /dev/null && dotnet --version > /dev/null 2>&1; }; then
        return 1
    fi
    [[ -f .godot-bin/installed && "$(head -n 1 .godot-bin/installed)" == "$(pinned GodotLinuxSha512)" ]] || return 1
    [[ -x ".godot-bin/$(pinned GodotLinuxEditor)" ]]
}

if ! ready; then
    step "Setup: the submodules, the .NET SDK, Godot and the first build (a few minutes, once)"
    ./setup.sh || failed "Setup failed: its error is above."
fi

if [[ ! -f MessyArmy/.godot/mono/temp/bin/Debug/MessyArmy.dll ]]; then
    step "Build: the Godot project"
    dotnet="dotnet"
    [[ -x .dotnet/dotnet ]] && dotnet=".dotnet/dotnet"
    "$dotnet" build MessyArmy/MessyArmy.csproj || failed "The build failed: its error is above."
fi

if [[ ! -d MessyArmy/.godot/imported ]]; then
    # Twice: the first loads the GDExtensions only once it has listed them, so FMOD's banks wait for the second, which
    # has its importer.
    step "Godot's first import of the project's assets"
    ./godot --headless --path MessyArmy --import || failed "Godot's import failed: its error is above."
    ./godot --headless --path MessyArmy --import || failed "Godot's import failed: its error is above."
fi

step "Godot's editor"
mkdir -p artifacts
# A session of its own, so that closing this terminal leaves it running.
setsid ./godot -e --path MessyArmy > artifacts/godot-editor.log 2>&1 < /dev/null &
editor=$!
sleep 2
kill -0 "$editor" 2> /dev/null ||
    failed "Godot's editor stopped as it started. The end of artifacts/godot-editor.log:
$(tail -n 5 artifacts/godot-editor.log)"
echo "Opening (its output: artifacts/godot-editor.log)."
