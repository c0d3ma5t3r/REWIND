#!/usr/bin/env bash
# Installs what building REWIND needs, on Ubuntu 24.04+ or Debian 13+ (apt). Other distributions:
# install the packages listed in packaging/deps/*.txt under your distribution's names.
#
#   packaging/install-build-deps.sh appimage   # .NET SDK + everything build.sh appimage needs
#   packaging/install-build-deps.sh flatpak    # .NET SDK + flatpak and flatpak-builder
#   packaging/install-build-deps.sh source     # .NET SDK + mpv, udev, eject, and MakeMKV's build needs
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
what="${1:?usage: install-build-deps.sh appimage|flatpak|source}"

if ! command -v apt-get >/dev/null; then
  echo "No apt-get here. Install the packages in $here/deps/ with your package manager, and the .NET 10 SDK" >&2
  echo "from https://learn.microsoft.com/dotnet/core/install/linux." >&2
  exit 1
fi

lists=()
case "$what" in
  appimage) lists=(apt-appimage.txt) ;;
  flatpak)  lists=(apt-flatpak.txt) ;;
  source)   lists=(apt-run.txt) ;;
  *) echo "Unknown target: $what (use appimage, flatpak or source)" >&2; exit 2 ;;
esac

packages=(dotnet-sdk-10.0)
[ "$what" = source ] && packages+=(build-essential pkg-config curl libssl-dev libexpat1-dev zlib1g-dev libavcodec-dev)
for list in "${lists[@]}"; do
  # shellcheck disable=SC2207
  packages+=($(grep -v '^#' "$here/deps/$list"))
done

sudo apt-get update
sudo apt-get install -y "${packages[@]}"
