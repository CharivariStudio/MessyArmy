#!/usr/bin/env bash
# One step to make a fresh clone build on Linux (or macOS): ./setup.sh
#
#  1. fetches the submodules (Flecs);
#  2. installs the .NET SDK that global.json pins into .dotnet/ in this repo, unless a matching one
#     is already found (global.json's sdk.paths makes any .NET 10 `dotnet` use .dotnet/);
#  3. checks what the native build needs from the system (a C/C++ runtime to link against, ICU);
#  4. restores the pinned .NET tools (CSharpier for C# layout, ReportGenerator for coverage);
#  5. runs `dotnet build`, which fetches the pinned clang, CMake and Ninja on first use.
#
# LOUM_DOTNET_DIR, when set, is where the SDK goes instead of .dotnet/ (for CI).
#
# Nothing is written outside this repo, except the toolchain cache of Toolchain.props. Run it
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

step "Submodules"
if git rev-parse --git-dir > /dev/null 2>&1; then
    # Only the pinned commit: Flecs's full history is ~200 MB (.gitmodules also says shallow).
    git submodule update --init --depth 1 Loum/Native/extern/flecs
    # The old code's submodule is only needed to build Legacy/; its server may need an account.
    git submodule update --init Legacy/Core/SoftwareBrewer \
        || echo "Legacy/Core/SoftwareBrewer couldn't be fetched: only Legacy/ needs it, carrying on."
elif [[ -f Loum/Native/extern/flecs/distr/flecs.c ]]; then
    echo "Not a git checkout, but Flecs is there: carrying on."
else
    fail "not a git checkout, and Flecs (Loum/Native/extern/flecs) is missing: clone the repo with git."
fi

step ".NET SDK"
version="$(sed -n 's/.*"version"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' global.json | head -n 1)"
[[ -n "$version" ]] || fail "no sdk version in global.json."

sdk_dir="${LOUM_DOTNET_DIR:-$root/.dotnet}"
# The dotnet to run: the system one if it finds a matching SDK (in .dotnet/ or its own), else ours.
dotnet=""
if command -v dotnet > /dev/null && dotnet --version > /dev/null 2>&1; then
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
    if command -v dotnet > /dev/null && dotnet --version > /dev/null 2>&1; then
        dotnet="dotnet"   # the system dotnet now finds .dotnet/ through global.json
    fi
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
fi

step "The pinned .NET tools (dotnet-tools.json)"
"$dotnet" tool restore

step "Build (fetches the native toolchain on the first run)"
"$dotnet" build Messy.slnx

step "Done"
if [[ "$dotnet" != "dotnet" ]]; then
    echo "No system dotnet finds this repo's SDK, so run it as .dotnet/dotnet, or put it on your PATH:"
    echo "    export PATH=\"$root/.dotnet:\$PATH\""
else
    echo "Build with \`dotnet build Messy.slnx\`, test with \`dotnet test Messy.slnx\`."
fi
