#!/usr/bin/env bash
# Makes this Linux machine a Forgejo Actions runner for this repo, label `linux`: jobs run on the
# host as you (no container), started by a systemd user service. Run it once:
#
#   .forgejo/runners/linux.sh
#
# It asks for the runner's UUID and token: on Forgejo, the repo's Settings → Actions → Runners →
# Create new runner. Create it on the repo, not in your user settings: a host runner runs
# whatever a workflow says, so it should only take this repo's jobs. Paste the token only here
# (it's the runner's password). Rerun to update the runner; the connection is kept (delete
# config.yml in the runner's folder to enter a new one). FORGEJO_URL overrides the instance
# taken from the `origin` remote.
set -euo pipefail

version=13.2.0
sha256=fadaec897f5e6641c363f87ecaf75f866f99c81b7097ec6b433e4c48123fcad1

fail() { printf '\033[31mrunner: %s\033[0m\n' "$1" >&2; exit 1; }

root="$(git -C "$(dirname "${BASH_SOURCE[0]}")" rev-parse --show-toplevel)"
remote="$(git -C "$root" remote get-url origin)"
instance="${FORGEJO_URL:-$(sed -nE 's#^(https?://[^/]+)/.*#\1#p' <<< "$remote")}"
[[ -n "$instance" ]] || fail "origin ($remote) isn't an https URL: set FORGEJO_URL=https://your.forgejo"

dir="${XDG_DATA_HOME:-$HOME/.local/share}/forgejo-runner"
mkdir -p "$dir"
cd "$dir"

binary="forgejo-runner-$version"
if [[ ! -x "$binary" ]]; then
    echo "Downloading forgejo-runner $version."
    curl -fsSL -o "$binary.partial" \
        "https://code.forgejo.org/forgejo/runner/releases/download/v$version/forgejo-runner-$version-linux-amd64"
    echo "$sha256  $binary.partial" | sha256sum --check --quiet || { rm -f "$binary.partial"; fail "checksum mismatch."; }
    chmod +x "$binary.partial"
    mv "$binary.partial" "$binary"
fi
ln -sfn "$binary" forgejo-runner

# The connection lives in config.yml, readable by you only: the token is the runner's password.
# `capacity: 2`, two jobs at once: CI's Linux jobs (ci.yml, decision 473) then run two at a time, the machine's
# rule of two heavy builders at most. A config.yml written before keeps its own value: to change it, edit
# `runner: capacity:` there and `systemctl --user restart forgejo-runner`.
if [[ ! -f config.yml ]]; then
    read -rp "Runner UUID (from $instance, the repo's Settings → Actions → Runners): " uuid
    read -rsp "Runner token: " token
    echo
    [[ -n "$uuid" && -n "$token" ]] || fail "both the UUID and the token are needed."
    (umask 077; cat > config.yml <<EOF
# Written by .forgejo/runners/linux.sh. Every key left out keeps the runner's default.
runner:
  capacity: 2
cache:
  enabled: true
server:
  connections:
    forgejo:
      url: $instance/
      uuid: $uuid
      token: $token
      labels:
        - linux:host
EOF
)
fi

mkdir -p "$HOME/.config/systemd/user"
cat > "$HOME/.config/systemd/user/forgejo-runner.service" <<EOF
[Unit]
Description=Forgejo Actions runner (Messy CI)
After=network-online.target

[Service]
WorkingDirectory=$dir
ExecStart=$dir/forgejo-runner daemon --config config.yml
Restart=on-failure
RestartSec=10

[Install]
WantedBy=default.target
EOF
systemctl --user daemon-reload
systemctl --user enable forgejo-runner > /dev/null
systemctl --user restart forgejo-runner

echo "The runner is up. Logs: journalctl --user -u forgejo-runner -f"
echo "It stops when you log out; to keep it running: loginctl enable-linger $USER"
