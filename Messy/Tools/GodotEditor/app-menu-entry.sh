#!/usr/bin/env bash
# Writes the app menu's entry for this clone (#426), "Messy: Godot editor", the counterpart of the Start menu entry
# StartMenuEntry.ps1 writes on Windows: GNOME Files runs no .desktop file outside the desktop folder, so the root's
# `Godot Editor.desktop` isn't enough there. It runs godot-editor.sh beside this script. setup.sh runs it, and
# godot-editor.sh each time it opens the editor, so an entry written before the launcher moved here (#445), which runs
# the old `Godot Editor.sh` at the root, is rewritten by the next double-click on `Godot Editor.desktop` or the next
# setup.
#
# Named by the clone's path, so that two clones get two entries; written on every run, so it follows the launcher; a
# clone moved elsewhere gets a new one. Linux only, never on CI, which has no menu.
set -euo pipefail

[[ "$(uname -s)" == "Linux" && -z "${CI:-}" ]] || exit 0

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
applications="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
entry="$applications/messy-godot-editor-$(printf '%s' "$root" | sha256sum | cut -c 1-12).desktop"
# The clone is the entry's working folder, a plain string whose \ alone is escaped, rather than a part of Exec, whose
# quoting GLib refuses for a path holding a %.
place="${root//\\/\\\\}"
mkdir -p "$applications"
cat > "$entry" << EOF
[Desktop Entry]
Type=Application
Name=Messy: Godot editor
Comment=Opens Godot's editor on $place, setting up what's missing first
Path=$place
Exec=bash Messy/Tools/GodotEditor/godot-editor.sh
Terminal=true
Categories=Development;
EOF
echo "The app menu has \"Messy: Godot editor\" for this clone ($entry)."
