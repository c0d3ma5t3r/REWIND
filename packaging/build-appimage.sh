#!/usr/bin/env bash
# Builds out/REWIND-<version>-x86_64.AppImage from out/publish (run publish.sh first).
# appimagetool is downloaded once into out/tools.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
id=io.github.c0d3ma5t3r.REWIND
version="${1:?usage: build-appimage.sh <version>}"
out="$root/out"
appdir="$out/AppDir"
tool="$out/tools/appimagetool-x86_64.AppImage"

rm -rf "$appdir"
mkdir -p "$appdir/usr/lib/rewind" "$appdir/usr/share/applications" "$appdir/usr/share/metainfo" \
  "$appdir/usr/share/icons/hicolor/scalable/apps"
cp -a "$out/publish/." "$appdir/usr/lib/rewind/"
install -m755 "$root/packaging/appimage/AppRun" "$appdir/AppRun"
install -m644 "$root/packaging/$id.desktop" "$appdir/$id.desktop"
install -m644 "$root/packaging/$id.desktop" "$appdir/usr/share/applications/$id.desktop"
install -m644 "$root/packaging/$id.svg" "$appdir/$id.svg"
install -m644 "$root/packaging/$id.svg" "$appdir/usr/share/icons/hicolor/scalable/apps/$id.svg"
install -m644 "$root/packaging/$id.metainfo.xml" "$appdir/usr/share/metainfo/$id.appdata.xml"

if [ ! -x "$tool" ]; then
  mkdir -p "$(dirname "$tool")"
  curl -fsSL -o "$tool" https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-x86_64.AppImage
  chmod +x "$tool"
fi

chmod -R a+rX "$appdir"
ARCH=x86_64 VERSION="$version" "$tool" --appimage-extract-and-run --no-appstream \
  "$appdir" "$out/REWIND-$version-x86_64.AppImage"
