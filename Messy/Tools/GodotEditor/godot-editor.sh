#!/usr/bin/env bash
# Opens the game's Godot editor on Linux (#426, #445): `Godot Editor.desktop`, at the repo's root, runs it in a
# terminal, and so does the app menu's "Messy: Godot editor" (GNOME Files runs no .desktop file outside the desktop
# folder), which app-menu-entry.sh beside it writes; or run it from a terminal. Kept here rather than at the root, so
# that Windows' Explorer, which hides known extensions, shows one "Godot Editor" there, `Godot Editor.cmd`. The first
# run sets up what's missing, in order, its progress shown:
#
#  1. ./setup.sh (the submodules, the .NET SDK, Godot, the first build, the app menu entry: a few minutes, once), when
#     no .NET SDK that global.json accepts is found (.dotnet/ or the system's) or Godot.props' Godot isn't the one in
#     .godot-bin/ (a fresh clone, or a changed pin); else only the app menu entry, app-menu-entry.sh;
#  2. `dotnet build MessyArmy/MessyArmy.csproj`, when the Godot project's Debug assemblies are missing;
#  3. `./godot --headless --path MessyArmy --import`, twice, when Godot hasn't imported the project's assets yet
#     (MessyArmy/.godot/imported/);
#
# then starts the editor on its own (its output in artifacts/godot-editor.log) and returns, so its terminal closes.
# Later runs only start it. It opens what's checked out: it never pulls nor switches branches. A step that fails keeps
# the terminal open on its error until a key is pressed.
#
# Run on Windows (Git Bash, MSYS2 or Cygwin, which Git for Windows opens a .sh with), it hands over to Windows'
# launcher, `Godot Editor.cmd`, in a console of its own, as a double-click on it would, and does nothing else.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
cd "$root"

case "$(uname -s)" in
    MINGW* | MSYS* | CYGWIN*)
        echo "On Windows: handing over to Windows' launcher, Godot Editor.cmd, in a console of its own."
        # Neither Git Bash (MSYS_NO_PATHCONV) nor MSYS2 (MSYS2_ARG_CONV_EXCL) turns /c into a path; `start` opens the
        # .cmd in a new console, where its own steps and prompts run as they do from Explorer.
        MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' exec cmd.exe /c start "Godot Editor" "Godot Editor.cmd"
        ;;
esac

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
else
    # Setup writes it; a clone whose entry runs an older launcher, or set up before the entry existed, gets it here,
    # and every run keeps it in step. A failure only warns: the editor still opens.
    Messy/Tools/GodotEditor/app-menu-entry.sh ||
        printf '\033[33mWriting the app menu entry failed (see above): the editor opens all the same.\033[0m\n'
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
