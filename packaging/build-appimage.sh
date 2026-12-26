#!/usr/bin/env bash
# Builds out/REWIND-<version>-x86_64.AppImage from out/publish (run publish.sh first), with MakeMKV
# built by makemkv/build.sh. appimagetool is downloaded once into out/tools.
# mpv (with libbluray, libdvdcss and libplacebo) is built by mpv/build.sh into usr/lib/mpv, with ffprobe beside it.
# mkvmerge and mkvextract (MKVToolNix, from the build machine's packages) split one title into episodes.
# HandBrakeCLI is built by handbrake/build.sh into usr/lib/handbrake.
# Set REWIND_NO_MAKEMKV=1, REWIND_NO_MPV=1 or REWIND_NO_HANDBRAKE=1 to leave one out (the app then uses the system's).
set -euo pipefail
# Files the AppImage carries must be world-readable, whatever the builder's umask (appimagetool
# rewrites the .desktop file itself, so a chmod afterwards is not enough).
umask 022
root="$(cd "$(dirname "$0")/.." && pwd)"
id=io.github.c0d3ma5t3r.REWIND
version="${1:?usage: build-appimage.sh <version>}"
out="$root/out"
appdir="$out/AppDir"
tool="$out/tools/appimagetool-x86_64.AppImage"

[ -x "$out/publish/rewind" ] || "$root/packaging/publish.sh"

rm -rf "$appdir"
mkdir -p "$appdir/usr/lib/rewind" "$appdir/usr/share/applications" "$appdir/usr/share/metainfo" \
  "$appdir/usr/share/icons/hicolor/scalable/apps"
cp -a "$out/publish/." "$appdir/usr/lib/rewind/"
install -m755 "$root/packaging/appimage/AppRun" "$appdir/AppRun"
install -m644 "$root/packaging/$id.desktop" "$appdir/$id.desktop"
install -m644 "$root/packaging/$id.desktop" "$appdir/usr/share/applications/$id.desktop"
install -m644 "$root/packaging/$id.svg" "$appdir/$id.svg"
# appimagetool makes .DirIcon from a PNG named after Icon= in the top level of the AppDir.
install -m644 "$root/packaging/$id.png" "$appdir/$id.png"
install -Dm644 "$root/packaging/$id.png" "$appdir/usr/share/icons/hicolor/256x256/apps/$id.png"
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

if [ "${REWIND_NO_MPV:-}" != 1 ]; then
  # mpv and the libraries it needs live in usr/lib/mpv. Its wrapper puts mpv/lib on LD_LIBRARY_PATH,
  # so libbluray finds libmmbd (MakeMKV's AACS and BD+ library) and libdvdread finds libdvdcss.
  mp="$appdir/usr/lib/mpv"
  stage="$out/mpv-stage"
  [ -x "$stage/usr/bin/mpv" ] || "$root/packaging/mpv/build.sh" "$stage"
  mkdir -p "$mp/bin" "$mp/lib" "$mp/wrap"
  cp -a "$stage/usr/bin/mpv" "$mp/bin/"
  cp -a "$stage/usr/lib/"lib*.so* "$mp/lib/"
  cp -a "$stage/usr/share/licenses" "$mp/"
  if [ -d "$appdir/usr/lib/makemkv/lib" ]; then
    cp -a "$appdir/usr/lib/makemkv/lib/"libmmbd.so* "$mp/lib/"
  fi
  # ffprobe (from the ffmpeg package) reads file details for the Library. It uses the same FFmpeg
  # libraries as mpv, so it adds little beyond itself.
  cp -L "$(command -v ffprobe)" "$mp/bin/ffprobe"
  "$root/packaging/appimage/bundle-libs.sh" "$mp/lib" "$mp/bin/mpv" "$mp/bin/ffprobe" "$mp/lib/"lib*.so*
  install -m755 "$root/packaging/appimage/mpv-wrapper" "$mp/wrap/mpv"
  install -m755 "$root/packaging/appimage/ffprobe-wrapper" "$mp/wrap/ffprobe"
fi

# mkvmerge and mkvextract live in usr/lib/mkvtoolnix, with their libraries (Qt Core, Boost, libmatroska),
# behind wrappers like mpv's. They come from the mkvtoolnix package (packaging/deps/apt.txt).
mk="$appdir/usr/lib/mkvtoolnix"
mkdir -p "$mk/bin" "$mk/lib" "$mk/wrap" "$mk/licenses"
install -m755 "$root/packaging/appimage/mkvtoolnix-wrapper" "$mk/mkvtoolnix-wrapper"
for t in mkvmerge mkvextract; do
  cp -L "$(command -v "$t")" "$mk/bin/$t"
  ln -s ../mkvtoolnix-wrapper "$mk/wrap/$t"
done
cp /usr/share/doc/mkvtoolnix/copyright "$mk/licenses/"
"$root/packaging/appimage/bundle-libs.sh" "$mk/lib" "$mk/bin/"*

# Tesseract reads picture subtitles, to confirm episodes. It lives in usr/lib/tesseract with its libraries
# and English data, from the tesseract-ocr packages (packaging/deps/apt.txt).
ts="$appdir/usr/lib/tesseract"
mkdir -p "$ts/bin" "$ts/lib" "$ts/wrap" "$ts/tessdata" "$ts/licenses"
cp -L "$(command -v tesseract)" "$ts/bin/tesseract"
tessdata="$(tesseract --list-langs 2>&1 | sed -n 's/.*"\(.*\)".*/\1/p')"
cp -L "$tessdata/eng.traineddata" "$ts/tessdata/"
cp /usr/share/doc/tesseract-ocr/copyright "$ts/licenses/"
"$root/packaging/appimage/bundle-libs.sh" "$ts/lib" "$ts/bin/tesseract"
install -m755 "$root/packaging/appimage/tesseract-wrapper" "$ts/wrap/tesseract"

if [ "${REWIND_NO_HANDBRAKE:-}" != 1 ]; then
  # HandBrakeCLI (the smaller copies) lives in usr/lib/handbrake with its libraries, behind a wrapper.
  hb="$appdir/usr/lib/handbrake"
  hbstage="$out/handbrake-stage"
  [ -x "$hbstage/usr/bin/HandBrakeCLI" ] || "$root/packaging/handbrake/build.sh" "$hbstage"
  mkdir -p "$hb/bin" "$hb/lib" "$hb/wrap" "$hb/licenses"
  cp -a "$hbstage/usr/bin/HandBrakeCLI" "$hb/bin/"
  cp "$hbstage/usr/share/licenses/handbrake/COPYING" "$hb/licenses/"
  "$root/packaging/appimage/bundle-libs.sh" "$hb/lib" "$hb/bin/HandBrakeCLI"
  install -m755 "$root/packaging/appimage/handbrake-wrapper" "$hb/wrap/HandBrakeCLI"
fi

if [ ! -x "$tool" ]; then
  mkdir -p "$(dirname "$tool")"
  curl -fsSL -o "$tool" https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-x86_64.AppImage
  chmod +x "$tool"
fi

chmod -R a+rX "$appdir"
chmod a+rx "$appdir/AppRun"
ARCH=x86_64 VERSION="$version" "$tool" --appimage-extract-and-run --no-appstream \
  "$appdir" "$out/REWIND-$version-x86_64.AppImage"
