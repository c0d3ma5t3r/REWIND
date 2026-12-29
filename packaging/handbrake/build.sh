#!/usr/bin/env bash
# Builds HandBrakeCLI (no GUI) from the pinned release source in versions.env into <stage>/usr/bin.
# HandBrake fetches its own pinned FFmpeg, x265, SVT-AV1, dav1d and zimg (checked by their SHA-256) and
# links them in; the rest (x264, libass, Opus, …) comes from the build machine and is bundled later.
# Hardware encoders (NVENC, QSV, VCE) are left out: REWIND's smaller copies use x265 on the CPU.
#
# Build needs: packaging/deps/apt.txt. Takes 15–30 minutes; release.yml caches the result.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
stage="$(mkdir -p "${1:?usage: build.sh <stage-dir>}" && cd "$1" && pwd)"
work="${2:-$here/../../out/handbrake-work}"
# shellcheck source=versions.env
. "$here/versions.env"

mkdir -p "$work"
cd "$work"
tarball="HandBrake-$HANDBRAKE_VERSION-source.tar.bz2"
[ -f "$tarball" ] || curl -fsSL -o "$tarball" \
  "https://github.com/HandBrake/HandBrake/releases/download/$HANDBRAKE_VERSION/$tarball"
echo "$HANDBRAKE_SHA256  $tarball" | sha256sum -c --quiet -
src="HandBrake-$HANDBRAKE_VERSION"
rm -rf "$src"
tar -xjf "$tarball"

# Without this, configure finds REWIND's own git repository above it and names the build after that commit
# instead of the release in version.txt.
export GIT_CEILING_DIRECTORIES="$PWD"
cd "$src"
./configure --disable-gtk --disable-nvenc --disable-nvdec --disable-qsv --disable-vce --disable-numa \
  --launch-jobs="$(nproc)" --launch
install -Dm755 -s build/HandBrakeCLI "$stage/usr/bin/HandBrakeCLI"
install -Dm644 COPYING "$stage/usr/share/licenses/handbrake/COPYING"
"$stage/usr/bin/HandBrakeCLI" --version 2>/dev/null | head -1
