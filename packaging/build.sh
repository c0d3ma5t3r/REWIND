#!/usr/bin/env bash
# Builds REWIND from a clone. install-appimage.sh runs this for you (after packaging/install-build-deps.sh).
#
#   packaging/build.sh [appimage]  # out/REWIND-<version>-x86_64.AppImage, with makemkvcon and mpv inside
#   packaging/build.sh tools [mpv] # for development: makemkvcon (and mpv) into ~/.local, for "dotnet run"
#
# The version is the <Version> in Directory.Build.props (or $REWIND_VERSION).
# Each step is its own script, which can also be run alone:
#   publish.sh          self-contained .NET build of the app into out/publish
#   makemkv/build.sh    downloads MakeMKV from makemkv.com (checksums in makemkv/versions.env) and builds it
#   mpv/build.sh        builds mpv, libbluray, libdvdcss and libplacebo from pinned tags (mpv/versions.env)
#   build-appimage.sh   packs out/publish, MakeMKV and mpv into an AppImage (downloads appimagetool once)
set -euo pipefail
# Build output is packaged for other users, so keep it world-readable whatever the umask.
umask 022
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/.." && pwd)"
target="${1:-appimage}"
version="${REWIND_VERSION:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")}"

need() {
  local missing=()
  for tool in "$@"; do command -v "$tool" >/dev/null || missing+=("$tool"); done
  if [ ${#missing[@]} -gt 0 ]; then
    echo "Missing: ${missing[*]}. Run packaging/install-build-deps.sh (or just ./install-appimage.sh)." >&2
    exit 1
  fi
}

case "$target" in
  appimage)
    need dotnet cc make pkg-config meson ninja git curl
    "$here/publish.sh"
    "$here/build-appimage.sh" "$version"
    file="$root/out/REWIND-$version-x86_64.AppImage"
    echo
    echo "Built $file"
    echo "Install it with ./install-appimage.sh, or run it from here:  \"$file\""
    ;;
  tools)
    # makemkvcon (and optionally mpv) for "dotnet run": installed under ~/.local/lib/rewind-tools with
    # wrappers in ~/.local/bin, which most desktops put on PATH.
    need cc make pkg-config curl
    dest="$HOME/.local/lib/rewind-tools"
    bin="$HOME/.local/bin"
    mkdir -p "$dest" "$bin"
    stage="$root/out/makemkv-stage"
    [ -x "$stage/usr/bin/makemkvcon" ] || "$here/makemkv/build.sh" "$stage"
    rm -rf "$dest/makemkv" && mkdir -p "$dest/makemkv/lib" "$dest/makemkv/wrap"
    cp -a "$stage/usr/bin" "$stage/usr/share" "$dest/makemkv/"
    cp -a "$stage/usr/lib/"lib*.so* "$dest/makemkv/lib/"
    install -m755 "$here/appimage/makemkvcon-wrapper" "$dest/makemkv/wrap/makemkvcon"
    ln -sf "$dest/makemkv/wrap/makemkvcon" "$bin/makemkvcon"
    echo "Installed makemkvcon: $bin/makemkvcon"
    if [ "${2:-}" = mpv ]; then
      need meson ninja git
      mstage="$root/out/mpv-stage"
      [ -x "$mstage/usr/bin/mpv" ] || "$here/mpv/build.sh" "$mstage"
      rm -rf "$dest/mpv" && mkdir -p "$dest/mpv/wrap"
      cp -a "$mstage/usr/bin" "$mstage/usr/lib" "$dest/mpv/"
      cp -a "$dest/makemkv/lib/"libmmbd.so* "$dest/mpv/lib/"
      install -m755 "$here/appimage/mpv-wrapper" "$dest/mpv/wrap/mpv"
      ln -sf "$dest/mpv/wrap/mpv" "$bin/mpv"
      echo "Installed mpv: $bin/mpv"
    fi
    case ":$PATH:" in *":$bin:"*) ;; *) echo "Add $bin to PATH, or set the paths in REWIND's Settings." ;; esac
    ;;
  *)
    echo "Unknown target: $target (use appimage or tools)" >&2
    exit 2
    ;;
esac
