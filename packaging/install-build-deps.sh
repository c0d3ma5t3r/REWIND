#!/usr/bin/env bash
# Installs what building REWIND needs, on Ubuntu 24.04+ or Debian 13+ (apt): the .NET 10 SDK and the
# packages in packaging/deps/apt.txt. install-appimage.sh runs it for you. Other distributions: install those
# packages under your distribution's names, and the .NET 10 SDK.
#
# Packages that were not installed before are noted in ~/.local/state/rewind/build-deps-appimage.txt,
# so packaging/uninstall.sh deps removes exactly those and leaves alone anything you already had.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"

if ! command -v apt-get >/dev/null; then
  echo "No apt-get here. Install the packages in $here/deps/apt.txt with your package manager, and the" >&2
  echo ".NET 10 SDK from https://learn.microsoft.com/dotnet/core/install/linux. Then run install-appimage.sh again." >&2
  exit 1
fi

# shellcheck disable=SC2207
packages=(dotnet-sdk-10.0 $(grep -v '^#' "$here/deps/apt.txt"))

state="${XDG_STATE_HOME:-$HOME/.local/state}/rewind"
mkdir -p "$state"
new=()
for p in "${packages[@]}"; do
  dpkg-query -W -f='${Status}' "$p" 2>/dev/null | grep -q '^install ok installed' || new+=("$p")
done

if [ ${#new[@]} -eq 0 ]; then
  echo "All build packages are already installed."
  exit 0
fi
echo "Installing ${#new[@]} package(s) with apt (sudo asks for your password)."
sudo apt-get update
sudo apt-get install -y "${packages[@]}"
printf '%s\n' "${new[@]}" >> "$state/build-deps-appimage.txt"
sort -u -o "$state/build-deps-appimage.txt" "$state/build-deps-appimage.txt"
echo "Installed ${#new[@]} new package(s). Remove them later with: packaging/uninstall.sh deps"
