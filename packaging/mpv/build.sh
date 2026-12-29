#!/usr/bin/env bash
# Builds mpv with Blu-ray and DVD support from the pinned tags in versions.env and installs it into
# <stage>/usr: libbluray, libdvdcss, libplacebo and mpv, with mpv finding the two libraries next to it (rpath).
# FFmpeg, libass and the rest come from the build machine (Ubuntu 24.04) and are bundled later.
#
# Build needs: see the "mpv build dependencies" step in .github/workflows/release.yml.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
stage="$(mkdir -p "${1:?usage: build.sh <stage-dir>}" && cd "$1" && pwd)"
work="${2:-$here/../../out/mpv-work}"
# shellcheck source=versions.env
. "$here/versions.env"

mkdir -p "$work"
cd "$work"
checkout() {
  local url="$1" tag="$2" commit="$3" dir="$4"
  # A checkout left from an older pin is fetched again.
  if [ -d "$dir" ] && [ "$(git -C "$dir" rev-parse HEAD 2>/dev/null)" != "$commit" ]; then
    rm -rf "$dir"
  fi
  if [ ! -d "$dir" ]; then
    git -c advice.detachedHead=false clone -q --depth 1 --branch "$tag" --recurse-submodules --shallow-submodules "$url" "$dir"
  fi
  local got
  got="$(git -C "$dir" rev-parse HEAD)"
  [ "$got" = "$commit" ] || { echo "$dir: tag $tag is $got, expected $commit" >&2; exit 1; }
}
checkout https://code.videolan.org/videolan/libbluray.git "$LIBBLURAY_VERSION" "$LIBBLURAY_COMMIT" libbluray
checkout https://code.videolan.org/videolan/libdvdcss.git "$LIBDVDCSS_VERSION" "$LIBDVDCSS_COMMIT" libdvdcss
checkout https://github.com/haasn/libplacebo.git "v$LIBPLACEBO_VERSION" "$LIBPLACEBO_COMMIT" libplacebo
checkout https://github.com/mpv-player/mpv.git "v$MPV_VERSION" "$MPV_COMMIT" mpv

# libbluray and libplacebo go into a private prefix that mpv's build finds through pkg-config.
deps="$work/deps"
export PKG_CONFIG_PATH="$deps/lib/x86_64-linux-gnu/pkgconfig:$deps/lib/pkgconfig${PKG_CONFIG_PATH:+:$PKG_CONFIG_PATH}"

build() {
  local dir="$1"; shift
  rm -rf "$dir/build"
  meson setup "$dir/build" "$dir" --buildtype=release "$@"
  meson compile -C "$dir/build"
}

# BD-J (Java menus) is left out: it needs a JDK at build time and Java at run time.
build libbluray --prefix="$deps" -Dbdj_jar=disabled -Denable_tools=false -Denable_docs=false
meson install -C libbluray/build --quiet

build libdvdcss --prefix="$deps"
meson install -C libdvdcss/build --quiet

build libplacebo --prefix="$deps" -Ddemos=false -Dtests=false
meson install -C libplacebo/build --quiet

# PipeWire output is left out: PulseAudio output reaches PipeWire too, and it keeps mpv from needing
# a libpipewire that matches the host's.
build mpv --prefix=/usr -Dlibmpv=false -Dcplayer=true -Dlibbluray=enabled -Ddvdnav=enabled -Dpipewire=disabled \
  -Dmanpage-build=disabled -Dhtml-build=disabled -Dpdf-build=disabled \
  -Dc_link_args="-Wl,-rpath,\$ORIGIN/../lib"
DESTDIR="$stage" meson install -C mpv/build --quiet

# The pinned libbluray, libplacebo and libdvdcss go in usr/lib, where mpv's rpath ($ORIGIN/../lib) finds them.
mkdir -p "$stage/usr/lib"
for lib in libbluray libplacebo libdvdcss; do
  cp -a "$deps"/lib/x86_64-linux-gnu/$lib.so* "$stage/usr/lib/" 2>/dev/null || cp -a "$deps"/lib/$lib.so* "$stage/usr/lib/"
done


install -Dm644 mpv/LICENSE.GPL "$stage/usr/share/licenses/mpv/LICENSE.GPL"
install -Dm644 libbluray/COPYING "$stage/usr/share/licenses/libbluray/COPYING"
install -Dm644 libdvdcss/COPYING "$stage/usr/share/licenses/libdvdcss/COPYING"
install -Dm644 libplacebo/LICENSE "$stage/usr/share/licenses/libplacebo/LICENSE"
echo "mpv $MPV_VERSION staged in $stage/usr"
