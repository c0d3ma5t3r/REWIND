#!/usr/bin/env bash
# Downloads MakeMKV from makemkv.com, checks the archives against versions.env, builds the open-source
# part (makemkv-oss: libmakemkv, libdriveio, libmmbd) without the GUI, and installs it together with
# the prebuilt makemkvcon from makemkv-bin into <stage>/usr. makemkvcon itself is not modified.
#
# Build needs: build-essential pkg-config libssl-dev libexpat1-dev zlib1g-dev libavcodec-dev
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
stage="${1:?usage: build.sh <stage-dir>}"
work="${2:-$here/../../out/makemkv-work}"
# shellcheck source=versions.env
. "$here/versions.env"
v="$MAKEMKV_VERSION"

mkdir -p "$work" "$stage"
cd "$work"
fetch() {
  local name="$1" sum="$2"
  [ -f "$name" ] || curl -fsSL -o "$name" "https://www.makemkv.com/download/$name" \
    || curl -fsSL -o "$name" "https://www.makemkv.com/download/old/$name"
  echo "$sum  $name" | sha256sum -c -
}
fetch "makemkv-oss-$v.tar.gz" "$MAKEMKV_OSS_SHA256"
fetch "makemkv-bin-$v.tar.gz" "$MAKEMKV_BIN_SHA256"

rm -rf "makemkv-oss-$v" "makemkv-bin-$v"
tar xzf "makemkv-oss-$v.tar.gz"
tar xzf "makemkv-bin-$v.tar.gz"

# Same flags as Flathub: MakeMKV 2.1.0 needs -fno-strict-aliasing.
export CFLAGS="${CFLAGS:-} -D__GNU_SOURCE -D__STDC_CONSTANT_MACROS -D__STDC_LIMIT_MACROS -D__STDC_FORMAT_MACROS -fno-strict-aliasing"
export CXXFLAGS="${CXXFLAGS:-} $CFLAGS"
(cd "makemkv-oss-$v" && ./configure --prefix=/usr --disable-gui --enable-allcodecs && make -j"$(nproc)" && make install DESTDIR="$stage")

# Installing makemkv-bin means accepting its EULA, which ships alongside it (share/licenses).
(cd "makemkv-bin-$v" && mkdir -p tmp && echo accepted > tmp/eula_accepted && make install DESTDIR="$stage" PREFIX=/usr)

install -Dm644 "makemkv-bin-$v/src/eula_en_linux.txt" "$stage/usr/share/licenses/makemkv/eula_en_linux.txt"
install -Dm644 "makemkv-oss-$v/License.txt" "$stage/usr/share/licenses/makemkv/License-oss.txt"
echo "MakeMKV $v staged in $stage/usr"
