#!/usr/bin/env bash
# Publishes REWIND as a self-contained linux-x64 build into out/publish.
set -euo pipefail
# Build output is packaged for other users, so keep it world-readable whatever the umask.
umask 022
root="$(cd "$(dirname "$0")/.." && pwd)"
rm -rf "$root/out/publish"
dotnet publish "$root/src/Rewind.App/Rewind.App.csproj" \
  -c Release -r linux-x64 --self-contained \
  -p:InvariantGlobalization=true \
  -p:DebugType=none \
  -o "$root/out/publish"
