#!/usr/bin/env bash
# Copies the shared libraries that the given ELF files need into <libdir>, leaving out the ones every
# desktop provides and that must match the host (glibc, libstdc++, graphics and display stacks).
set -euo pipefail
libdir="$1"; shift
exclude='^(ld-linux.*|libc|libm|libmvec|libdl|libpthread|librt|libresolv|libutil|libgcc_s|libstdc\+\+|libGL.*|libEGL|libGLX|libGLdispatch|libOpenGL|libdrm.*|libgbm|libva.*|libvdpau|libOpenCL|libX.*|libxcb.*|libxkbcommon.*|libwayland.*|libvulkan|libfontconfig|libfreetype|libasound|libpulse.*|libpipewire.*|libjack|libdbus-1|libsystemd|libudev|libz)\.so'
LD_LIBRARY_PATH="$libdir${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}" ldd "$@" 2>/dev/null \
  | awk '/=> \// { print $1, $3 }' | sort -u \
  | while read -r name path; do
      [[ "$name" =~ $exclude ]] && continue
      [ -e "$libdir/$name" ] || cp -L "$path" "$libdir/$name"
    done
