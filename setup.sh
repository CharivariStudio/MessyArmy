#!/usr/bin/env bash
# One step to make a fresh clone build on Linux (or macOS): ./setup.sh
#
#  1. fetches the submodules (Flecs, Blosc2 with zstd and lz4, the Mosaic library, SoftwareBrewer for a UI's values,
#     and Tracy for the Profile build);
#  2. installs the .NET SDK that global.json pins into .dotnet/ in this repo, unless a matching one
#     is already found (global.json's sdk.paths makes any `dotnet` from .NET 10 on use .dotnet/);
#  3. installs the Godot that Godot.props pins into .godot-bin/ (#426), where ./godot finds it, and, on Linux, an app
#     menu entry for this clone, "Messy: Godot editor", which runs `Godot Editor.sh` (neither on CI); and, where it
#     installed .dotnet/, sets Rider's .NET CLI for this clone to it, in Messy.sln.DotSettings.user (#442,
#     Messy/Tools/RiderToolset/RiderToolset.cs; not on CI);
#  4. checks what the native build needs from the system (a C/C++ runtime to link against, ICU),
#     and, as a warning only, what Tracy's viewer needs (its GUI development libraries);
#  5. restores the pinned .NET tools (CSharpier for C# layout, ReportGenerator for coverage);
#  6. runs `dotnet build`, which fetches the pinned clang, CMake and Ninja on first use.
#
# LOUM_DOTNET_DIR, when set, is where the SDK goes instead of .dotnet/ (for CI).
# LOUM_SDK_INSTALL=always, set by CI only, installs the pinned SDK there even when a system `dotnet` finds a
# matching one, and builds with it: CI builds with the SDK global.json pins, never a runner's own, and its jobs
# cache that folder for the jobs that build nothing (#292).
#
# Nothing is written outside this repo, except the toolchain cache of Toolchain.props and the app menu entry. Run it
# again at any time: each step skips what is already done. Windows: setup.ps1.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$root"

step() { printf '\n\033[1m== %s\033[0m\n' "$1"; }
fail() { printf '\n\033[31msetup: %s\033[0m\n' "$1" >&2; exit 1; }

# What to install on this distro, from /etc/os-release.
distro_hint() {
    local id="" like=""
    if [[ -r /etc/os-release ]]; then
        id="$(. /etc/os-release && echo "${ID:-}")"
        like="$(. /etc/os-release && echo "${ID_LIKE:-}")"
    fi
    case " $id $like " in
        *" arch "*)                 echo "sudo pacman -S --needed $1" ;;
        *" debian "*|*" ubuntu "*)  echo "sudo apt install $2" ;;
        *" fedora "*|*" rhel "*)    echo "sudo dnf install $3" ;;
        *" suse "*)                 echo "sudo zypper install $4" ;;
        *)                          echo "your package manager: $2 (Debian names)" ;;
    esac
}

# #418 removed Legacy/, Samples/ and the SoftwareBrewer submodule, but a pull leaves a clone's copies: git deletes
# neither a submodule's checked-out tree nor its git folder, so Messy.csproj would compile them. Removed only when HEAD
# tracks none of them, so checking out an older commit loses nothing. The submodule's git folder is this worktree's
# own (under .git/worktrees/<name>/modules in a linked worktree) or the main one's, under .git/modules; that one and the
# shared config are kept while another worktree still has the submodule's tree. This can go once every clone has run it.
# SoftwareBrewer, back in Loum/extern/ (#452), is a submodule named by its path, which none of the names below is.
remove_legacy_leftovers() {
    local removed=() dirs=() folder line own common dir name in_use="" list
    for folder in Legacy Samples; do
        if [[ -d "$folder" && -z "$(git ls-files -- "$folder")" ]]; then
            rm -rf "$folder"
            removed+=("$folder/")
        fi
    done
    if [[ -z "$(git config -f .gitmodules --get submodule.SoftwareBrewer.path || true)" ]]; then
        own="$(git rev-parse --path-format=absolute --git-dir)"
        common="$(git rev-parse --path-format=absolute --git-common-dir)"
        while IFS= read -r line; do
            if [[ "$line" == "worktree "* && -e "${line#worktree }/Legacy/Core/SoftwareBrewer/.git" ]]; then
                in_use="${line#worktree }"
            fi
        done < <(git worktree list --porcelain)
        [[ "$own" == "$common" ]] || dirs+=("$own")
        if [[ -n "$in_use" ]]; then
            echo "Kept the old SoftwareBrewer submodule's git folder and config: $in_use still has its tree."
        else
            dirs+=("$common")
            for name in SoftwareBrewer Legacy/Core/SoftwareBrewer; do
                if [[ -n "$(git config --get-regexp "^submodule\.$name\." || true)" ]]; then
                    git config --remove-section "submodule.$name"
                    removed+=("the submodule.$name config section")
                fi
            done
        fi
        for dir in ${dirs[@]+"${dirs[@]}"}; do   # bash 3.2 (macOS) calls an empty array unbound
            for name in SoftwareBrewer Legacy/Core/SoftwareBrewer; do
                if [[ -d "$dir/modules/$name" ]]; then
                    rm -rf "${dir:?}/modules/$name"
                    removed+=("$dir/modules/$name")
                fi
            done
            rmdir "$dir/modules/Legacy/Core" "$dir/modules/Legacy" 2> /dev/null || true
        done
    fi
    if (( ${#removed[@]} > 0 )); then
        printf -v list '%s, ' "${removed[@]}"
        echo "Removed what #418 left in this clone: ${list%, }."
    fi
}

step "Submodules"
if git rev-parse --git-dir > /dev/null 2>&1; then
    remove_legacy_leftovers
    # Only the pinned commit: Flecs's full history is ~200 MB (.gitmodules also says shallow).
    git submodule update --init --depth 1 Loum/Native/extern/flecs
    # Tracy, pinned the same way: the Profile build's client and its viewer (decisions 369 and 370).
    git submodule update --init --depth 1 Loum/Native/extern/tracy
    # Blosc2 and its two codecs, pinned the same way: a save's columns (decision 385).
    git submodule update --init --depth 1 Loum/Native/extern/c-blosc2 Loum/Native/extern/zstd Loum/Native/extern/lz4
    # The Mosaic library, pinned the same way, from the homelab's Forgejo: the routes' kernel (decision 478).
    git submodule update --init --depth 1 Loum/Native/extern/mosaic
    # SoftwareBrewer, the team's library, pinned the same way, from the homelab's Forgejo: a UI's values, Prop<T>
    # (decision 518). Named by its path, so the clean-up above, which removes the old submodule named SoftwareBrewer,
    # leaves it alone.
    git submodule update --init --depth 1 Loum/extern/SoftwareBrewer
elif [[ -f Loum/Native/extern/flecs/distr/flecs.c ]]; then
    echo "Not a git checkout, but Flecs is there: carrying on."
else
    fail "not a git checkout, and Flecs (Loum/Native/extern/flecs) is missing: clone the repo with git."
fi

step ".NET SDK"
version="$(sed -n 's/.*"version"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' global.json | head -n 1)"
[[ -n "$version" ]] || fail "no sdk version in global.json."

sdk_dir="${LOUM_DOTNET_DIR:-$root/.dotnet}"
# The dotnet to run: the system one if it finds a matching SDK (in .dotnet/ or its own), else ours. With
# LOUM_SDK_INSTALL=always, ours only: installed if it isn't there yet.
install_always=false
case "${LOUM_SDK_INSTALL:-}" in
    "") ;;
    always) install_always=true ;;
    *) fail "LOUM_SDK_INSTALL is '$LOUM_SDK_INSTALL': leave it unset, or set it to 'always'." ;;
esac
dotnet=""
if ! $install_always && command -v dotnet > /dev/null && dotnet --version > /dev/null 2>&1; then
    dotnet="dotnet"
elif [[ -x "$sdk_dir/dotnet" ]] && "$sdk_dir/dotnet" --version > /dev/null 2>&1; then
    dotnet="$sdk_dir/dotnet"
fi

if [[ -n "$dotnet" ]]; then
    echo "Found SDK $("$dotnet" --version)."
else
    echo "Installing SDK $version into $sdk_dir."
    command -v curl > /dev/null || fail "curl is needed to download the SDK: $(distro_hint curl curl curl curl)"
    installer="$(mktemp -d)"
    trap 'rm -rf "$installer"' EXIT
    curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$installer/dotnet-install.sh"
    bash "$installer/dotnet-install.sh" --version "$version" --install-dir "$sdk_dir" --no-path
    dotnet="$sdk_dir/dotnet"
    if ! $install_always && command -v dotnet > /dev/null && dotnet --version > /dev/null 2>&1; then
        dotnet="dotnet"   # the system dotnet now finds .dotnet/ through global.json
    fi
fi

step "Godot (Godot.props)"
# Downloaded once per pin, checked against its SHA-512, never fetched from anywhere else. Not on CI (CI=true, set by
# its runner): no runner starts Godot, and a normal run downloads next to nothing. `fast` builds the tool instead.
if [[ -n "${CI:-}" ]]; then
    echo "On CI: skipped."
else
    "$dotnet" run --file Messy/Tools/InstallGodot/InstallGodot.cs || fail "installing Godot failed (see above)."
fi

# GNOME Files runs no .desktop file outside the desktop folder, so `Godot Editor.desktop` isn't enough there: an entry
# of the app menu for this clone, named by its path so that two clones get two entries. Written on every run, so it
# follows the launcher's contents; a clone moved elsewhere gets a new one. Not on CI, which has no menu.
if [[ "$(uname -s)" == "Linux" && -z "${CI:-}" ]]; then
    applications="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
    entry="$applications/messy-godot-editor-$(printf '%s' "$root" | sha256sum | cut -c 1-12).desktop"
    # The clone is the entry's working folder, a plain string whose \ alone is escaped, rather than a part of Exec,
    # whose quoting GLib refuses for a path holding a %.
    place="${root//\\/\\\\}"
    mkdir -p "$applications"
    cat > "$entry" <<EOF
[Desktop Entry]
Type=Application
Name=Messy: Godot editor
Comment=Opens Godot's editor on $place, setting up what's missing first
Path=$place
Exec=bash "Godot Editor.sh"
Terminal=true
Categories=Development;
EOF
    echo "The app menu has \"Messy: Godot editor\" for this clone ($entry)."
fi

step "Rider (its .NET CLI for this clone)"
# Where setup installed .dotnet/ (#442): Rider's .NET CLI set to it, so that Rider runs Godot on the repo's .NET. Not
# on CI. A failure only warns: Rider then keeps its own setting.
if [[ -n "${CI:-}" ]]; then
    echo "On CI: skipped."
else
    "$dotnet" run --file Messy/Tools/RiderToolset/RiderToolset.cs ||
        printf '\033[33mSetting Rider'"'"'s .NET CLI failed (see above).\033[0m\n'
fi

if [[ "$(uname -s)" == "Linux" ]]; then
    step "System libraries"
    # The pinned clang links against the system's C library and libstdc++ (statically, so the
    # built library runs anywhere); g++ brings both, with their headers.
    libstdcxx="$(g++ -print-file-name=libstdc++.a 2> /dev/null || true)"
    if [[ "$libstdcxx" != /* || ! -e "$libstdcxx" ]]; then
        fail "the native build needs g++ and its static libstdc++. Install them with:
    $(distro_hint base-devel build-essential 'gcc-c++ libstdc++-static glibc-devel' gcc-c++)"
    fi
    # .NET needs ICU for culture data.
    libraries="$(ldconfig -p 2> /dev/null || true)"   # not piped into grep -q: pipefail would trip
    if [[ "$libraries" != *libicuuc* ]]; then
        fail ".NET needs ICU. Install it with:
    $(distro_hint icu libicu-dev libicu libicu-devel)"
    fi
    echo "g++, libstdc++ and ICU are there."
    # Tracy's viewer (Loum/Tools/Tracy/Tracy.cs, decision 370) only: Wayland's, or X11's when no
    # Wayland session runs (its own libraries CMake fetches). The rest of the build doesn't need them.
    if [[ -n "${WAYLAND_DISPLAY:-}" ]]; then
        viewer_modules="wayland-client wayland-egl wayland-cursor xkbcommon egl dbus-1"
        viewer_hint="$(distro_hint 'wayland libxkbcommon mesa dbus' 'libwayland-dev libxkbcommon-dev libegl-dev libdbus-1-dev' 'wayland-devel libxkbcommon-devel mesa-libEGL-devel dbus-devel' 'wayland-devel libxkbcommon-devel Mesa-libEGL-devel dbus-1-devel')"
    else
        viewer_modules="x11 xrandr xinerama xcursor xi dbus-1"
        viewer_hint="$(distro_hint 'libx11 libxrandr libxinerama libxcursor libxi dbus' 'libx11-dev libxrandr-dev libxinerama-dev libxcursor-dev libxi-dev libdbus-1-dev' 'libX11-devel libXrandr-devel libXinerama-devel libXcursor-devel libXi-devel dbus-devel' 'libX11-devel libXrandr-devel libXinerama-devel libXcursor-devel libXi-devel dbus-1-devel')"
    fi
    # shellcheck disable=SC2086 # the modules are separate words on purpose
    if command -v pkg-config > /dev/null && pkg-config --exists $viewer_modules; then
        echo "Tracy's viewer can be built (its GUI libraries are there)."
    else
        printf '\033[33mTracy'"'"'s viewer needs its GUI development libraries (only to profile):\n    %s\033[0m\n' "$viewer_hint"
    fi
fi

step "The pinned .NET tools (dotnet-tools.json)"
"$dotnet" tool restore

step "Build (fetches the native toolchain on the first run)"
"$dotnet" build Messy.slnx

step "Done"
if $install_always; then
    echo "Built with $dotnet (LOUM_SDK_INSTALL=always)."
elif [[ "$dotnet" != "dotnet" ]]; then
    echo "No system dotnet finds this repo's SDK, so run it as .dotnet/dotnet, or put it on your PATH:"
    echo "    export PATH=\"$root/.dotnet:\$PATH\""
else
    echo "Build with \`dotnet build Messy.slnx\`, test with \`dotnet test Messy.slnx\`."
fi
if [[ "$(uname -s)" == "Linux" ]]; then
    echo "Open Godot's editor with a double-click on \`Godot Editor.desktop\`, or \`./godot -e --path MessyArmy\`."
fi
