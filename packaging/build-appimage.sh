#!/usr/bin/env bash
# Builds out/REWIND-<version>-x86_64.AppImage from out/publish (run publish.sh first), with MakeMKV
# built by makemkv/build.sh. appimagetool is downloaded once into out/tools.
# Set REWIND_NO_MAKEMKV=1 to leave MakeMKV out (the app then uses the system's makemkvcon).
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

if [ "${REWIND_NO_MAKEMKV:-}" != 1 ]; then
  # makemkvcon and its libraries live in usr/lib/makemkv; a wrapper puts that lib folder on
  # LD_LIBRARY_PATH for makemkvcon alone, so other tools (mpv) never load the bundled libraries.
  mm="$appdir/usr/lib/makemkv"
  stage="$out/makemkv-stage"
  [ -x "$stage/usr/bin/makemkvcon" ] || "$root/packaging/makemkv/build.sh" "$stage"
  mkdir -p "$mm/bin" "$mm/lib" "$mm/wrap"
  cp -a "$stage/usr/bin/." "$mm/bin/"
  cp -a "$stage/usr/share" "$mm/"
  cp -a "$stage/usr/lib/"lib*.so* "$mm/lib/"
  "$root/packaging/appimage/bundle-libs.sh" "$mm/lib" "$mm/bin/makemkvcon" "$mm/lib/"lib*.so*
  install -m755 "$root/packaging/appimage/makemkvcon-wrapper" "$mm/wrap/makemkvcon"
fi

if [ ! -x "$tool" ]; then
  mkdir -p "$(dirname "$tool")"
  curl -fsSL -o "$tool" https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-x86_64.AppImage
  chmod +x "$tool"
fi

chmod -R a+rX "$appdir"
ARCH=x86_64 VERSION="$version" "$tool" --appimage-extract-and-run --no-appstream \
  "$appdir" "$out/REWIND-$version-x86_64.AppImage"
