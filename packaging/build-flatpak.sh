#!/usr/bin/env bash
# Builds out/REWIND-<version>-x86_64.flatpak, a single-file bundle, from out/publish (run publish.sh
# first). Needs flatpak and flatpak-builder; the Freedesktop runtime is installed from Flathub for
# the current user if it is missing. Install the result with:
#   flatpak install --user REWIND-<version>-x86_64.flatpak
set -euo pipefail
# Build output is packaged for other users, so keep it world-readable whatever the umask.
umask 022
root="$(cd "$(dirname "$0")/.." && pwd)"
id=io.github.c0d3ma5t3r.REWIND
version="${1:?usage: build-flatpak.sh <version>}"
out="$root/out"
manifest="$root/packaging/flatpak/$id.yml"
runtime_version="$(sed -n "s/^runtime-version: '\(.*\)'/\1/p" "$manifest")"

[ -x "$out/publish/rewind" ] || "$root/packaging/publish.sh"

rm -rf "$out/flatpak-src" "$out/flatpak-build" "$out/flatpak-repo"
mkdir -p "$out/flatpak-src"
cp -a "$out/publish" "$out/flatpak-src/publish"
cp "$root/packaging/$id.desktop" "$root/packaging/$id.svg" "$root/packaging/$id.metainfo.xml" "$out/flatpak-src/"

flatpak remote-add --user --if-not-exists flathub https://dl.flathub.org/repo/flathub.flatpakrepo
# Note the SDK if this build installs it, so packaging/uninstall.sh build can remove it again.
state="${XDG_STATE_HOME:-$HOME/.local/state}/rewind"
if ! flatpak info --user "org.freedesktop.Sdk//$runtime_version" >/dev/null 2>&1; then
  mkdir -p "$state" && echo "org.freedesktop.Sdk//$runtime_version" >> "$state/flatpak-sdk.txt"
fi
flatpak install --user --noninteractive --or-update flathub \
  "org.freedesktop.Platform//$runtime_version" "org.freedesktop.Sdk//$runtime_version"

flatpak-builder --user --force-clean --disable-rofiles-fuse --state-dir="$out/flatpak-builder-state" \
  --default-branch=stable --repo="$out/flatpak-repo" \
  "$out/flatpak-build" "$manifest"
flatpak build-bundle --runtime-repo=https://dl.flathub.org/repo/flathub.flatpakrepo \
  "$out/flatpak-repo" "$out/REWIND-$version-x86_64.flatpak" "$id" stable
