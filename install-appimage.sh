#!/usr/bin/env bash
# Builds REWIND from this clone and installs it, in one go:
#
#   ./install-appimage.sh
#
#   1. installs the build packages with apt (the .NET 10 SDK, compilers, mpv's libraries); sudo asks
#      for your password, and only packages you did not have are noted for uninstall-appimage.sh
#   2. builds the AppImage, with makemkvcon and mpv inside (out/REWIND-<version>-x86_64.AppImage)
#   3. installs it as ~/.local/bin/rewind and adds REWIND to your app menu
#
# Run it again after a git pull to update. To remove REWIND: ./uninstall-appimage.sh
# Set REWIND_INSTALL_DIR to install somewhere other than ~/.local/bin.
set -euo pipefail
root="$(cd "$(dirname "$0")" && pwd)"
dest="${REWIND_INSTALL_DIR:-$HOME/.local/bin}"
version="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")"

step() { printf '\n\033[1m==> %s\033[0m\n' "$*"; }

step "1/3  Build packages"
"$root/packaging/install-build-deps.sh"

step "2/3  Building REWIND $version (the first build compiles MakeMKV and mpv, which takes a while)"
"$root/packaging/build.sh" appimage

step "3/3  Installing"
image="$root/out/REWIND-$version-x86_64.AppImage"
mkdir -p "$dest"
# Copy then rename, so an update works while an older REWIND is still running.
install -m755 "$image" "$dest/.rewind.new"
mv -f "$dest/.rewind.new" "$dest/rewind"
echo "Installed $dest/rewind"
"$dest/rewind" --install

echo
echo "REWIND $version is installed. Start it from your app menu, or run: rewind"
case ":$PATH:" in
  *":$dest:"*) ;;
  *) echo "($dest is not on your PATH yet; it usually is after you log out and back in.)" ;;
esac
echo "The build output in $root/out can be deleted with: ./uninstall-appimage.sh build"
