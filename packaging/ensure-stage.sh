#!/usr/bin/env bash
# Builds one dependency (makemkv, mpv or handbrake) into its stage folder, unless the stage already holds
# a build from the same versions.env and build.sh. A changed pin therefore rebuilds it after a git pull.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
name="${1:?usage: ensure-stage.sh <makemkv|mpv|handbrake> <stage-dir>}"
stage="${2:?usage: ensure-stage.sh <makemkv|mpv|handbrake> <stage-dir>}"
stamp="$stage/.built-from"
want="$(cat "$here/$name/versions.env" "$here/$name/build.sh" | sha256sum | cut -d' ' -f1)"

if [ -f "$stamp" ] && [ "$(cat "$stamp")" = "$want" ]; then
  exit 0
fi
rm -rf "$stage"
"$here/$name/build.sh" "$stage"
echo "$want" > "$stamp"
