#!/usr/bin/env bash
# CI's Linux step "Dependency mirrors" (.forgejo/workflows/ci.yml), one copy for every Linux job.
#
# Flecs, Tracy, Blosc2, zstd and lz4 come from mirrors the runner keeps (~/.cache/loum/<name>.git) instead of GitHub
# (Flecs ~15 s, Tracy 15 to 194 s). A mirror goes to GitHub only when it lacks the commit this checkout pins, so an
# outage there fails only a run with a new pin or a new mirror, and that run fails here, saying so. Git's environment
# config sends each submodule's URL there for every later step, so setup runs as it does for anyone; protocol.file.allow
# lets a submodule clone a local path. A fresh run skips this and clones from GitHub, as a new machine does. A
# repository's name is its folder under Loum/Native/extern. One left out of the list still works, cloned from GitHub
# each run.
#
# Jobs beside each other share the mirrors: each holds a lock through this step, so one clones or fetches while the
# others wait, then find it done. Git's readers are safe beside a fetch, and gc.autoDetach=false leaves no maintenance
# running once the step is over. A transfer stalled for two minutes fails the step, since it would otherwise keep the
# jobs beside it waiting.
set -euo pipefail

mkdir -p "$HOME/.cache/loum"
exec 9> "$HOME/.cache/loum/mirrors.lock"
flock 9
export GIT_HTTP_LOW_SPEED_LIMIT=1024 GIT_HTTP_LOW_SPEED_TIME=120

{
  echo "GIT_CONFIG_KEY_0=protocol.file.allow"
  echo "GIT_CONFIG_VALUE_0=always"
} >> "$GITHUB_ENV"
count=1
for repository in SanderMertens/flecs wolfpld/tracy Blosc/c-blosc2 facebook/zstd lz4/lz4; do
  name="${repository##*/}"
  source="https://github.com/$repository.git"
  mirror="$HOME/.cache/loum/$name.git"
  pinned="$(git rev-parse "HEAD:Loum/Native/extern/$name")"
  if [ ! -d "$mirror" ]; then git clone --mirror --quiet "$source" "$mirror"
  elif ! git -C "$mirror" cat-file -e "$pinned"; then git -c gc.autoDetach=false -C "$mirror" fetch --prune --quiet; fi
  git -C "$mirror" config uploadpack.allowReachableSHA1InWant true   # fetch the pinned commit alone
  {
    echo "GIT_CONFIG_KEY_$count=url.file://$mirror.insteadOf"
    echo "GIT_CONFIG_VALUE_$count=$source"
  } >> "$GITHUB_ENV"
  count=$((count + 1))
done
echo "GIT_CONFIG_COUNT=$count" >> "$GITHUB_ENV"
