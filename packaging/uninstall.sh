#!/usr/bin/env bash
# Removes what installing and building REWIND added. Each part asks before it deletes anything
# (add --yes to skip the questions).
#
#   packaging/uninstall.sh deps [appimage|flatpak|source|all]
#       Removes the apt packages that install-build-deps.sh installed for that target, and the packages
#       apt pulled in with them. They are found in two places: the list install-build-deps.sh keeps in
#       ~/.local/state/rewind, and apt's own history (/var/log/apt/history.log*), which also covers
#       installs made before that list existed. Packages you had before are kept, and so is a package
#       another target still needs. The flatpak package stays while a Flatpak app is installed.
#   packaging/uninstall.sh build
#       Deletes build output (out/, bin/, obj/), the Flatpak build cache, and the Freedesktop SDK if a
#       REWIND build installed it. The runtime stays: the REWIND Flatpak needs it.
#   packaging/uninstall.sh app [--purge]
#       Uninstalls the REWIND Flatpak, the AppImage's app-menu entry, and the makemkvcon/mpv that
#       "build.sh tools" put in ~/.local.
#       --purge also deletes REWIND's settings (~/.config/rewind). An AppImage is a single file:
#       delete it. MakeMKV's own files (~/.MakeMKV) are shared with MakeMKV and are kept.
#   packaging/uninstall.sh all [--purge]
#       app, then build, then deps all.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/.." && pwd)"
state="${XDG_STATE_HOME:-$HOME/.local/state}/rewind"
app_id=io.github.c0d3ma5t3r.REWIND

yes=0
purge=0
args=()
for a in "$@"; do
  case "$a" in
    --yes|-y) yes=1 ;;
    --purge) purge=1 ;;
    *) args+=("$a") ;;
  esac
done
set -- "${args[@]}"
what="${1:-}"

confirm() {
  [ "$yes" = 1 ] && return 0
  read -r -p "$1 [y/N] " answer
  [[ "$answer" =~ ^[Yy] ]]
}

# Packages apt installed (explicitly or as dependencies) in runs of install-build-deps.sh for a
# target, read from apt's history. Those runs are "apt-get install -y dotnet-sdk-10.0 ..." with the
# target's package list after it.
history_packages() {
  local target="$1" marker
  case "$target" in
    appimage) marker=" meson " ;;
    flatpak) marker=" flatpak-builder" ;;
    source) marker=" mpv udev eject" ;;
  esac
  local logs=(/var/log/apt/history.log*)
  [ -e "${logs[0]}" ] || return 0
  zcat -f "${logs[@]}" 2>/dev/null | awk -v m="$marker" '
    /^Commandline: / { ours = (index($0, "apt-get install -y dotnet-sdk-10.0 ") > 0 && index($0 " ", m) > 0); next }
    /^Start-Date: / { ours = 0 }
    ours && /^Install: / {
      sub(/^Install: /, "")
      n = split($0, parts, /\), /)
      for (i = 1; i <= n; i++) { split(parts[i], w, ":"); split(w[1], v, " "); print v[1] }
    }' | sort -u
}

remove_deps() {
  local target="$1" targets=() remove=() keep=()
  case "$target" in
    appimage|flatpak|source) targets=("$target") ;;
    all|"") targets=(appimage flatpak source) ;;
    *) echo "Unknown target: $target (use appimage, flatpak, source or all)" >&2; exit 2 ;;
  esac

  # Packages recorded or logged for the targets being removed, minus those another target still needs.
  local others=() t
  local other_list
  other_list="$(mktemp)"
  trap 'rm -f "$other_list"' RETURN
  for t in appimage flatpak source; do
    [[ " ${targets[*]} " == *" $t "* ]] && continue
    { [ -f "$state/build-deps-$t.txt" ] && cat "$state/build-deps-$t.txt"; history_packages "$t"; } >> "$other_list" || true
  done
  others=("$other_list")

  local p
  for t in "${targets[@]}"; do
    while read -r p; do
      [ -n "$p" ] || continue
      if [ ${#others[@]} -gt 0 ] && cat "${others[@]}" 2>/dev/null | grep -qx "$p"; then keep+=("$p"); continue; fi
      # udev is part of the system; never remove it.
      if [ "$p" = udev ] || [ "$p" = systemd ]; then continue; fi
      if [ "$p" = flatpak ] && command -v flatpak >/dev/null && [ -n "$(flatpak list --app --columns=application 2>/dev/null)" ]; then
        keep+=("$p"); continue
      fi
      if dpkg-query -W -f='${Status}' "$p" 2>/dev/null | grep -q '^install ok installed'; then remove+=("$p"); fi
    done < <({ [ -f "$state/build-deps-$t.txt" ] && cat "$state/build-deps-$t.txt"; history_packages "$t"; } | sort -u)
  done
  # The same package can come from several targets.
  if [ ${#remove[@]} -gt 0 ]; then mapfile -t remove < <(printf '%s\n' "${remove[@]}" | sort -u); fi

  if [ ${#remove[@]} -eq 0 ]; then
    echo "No build packages to remove for: ${targets[*]}."
  else
    echo "Build packages to remove (${#remove[@]}): ${remove[*]}"
    [ ${#keep[@]} -eq 0 ] || echo "Kept, still needed: ${keep[*]}"
    if confirm "Remove them and the packages apt installed with them?"; then
      local flag=()
      [ "$yes" = 1 ] && flag=(-y)
      sudo apt-get remove "${flag[@]}" "${remove[@]}"
      sudo apt-get autoremove "${flag[@]}"
    else
      return 0
    fi
  fi
  for t in "${targets[@]}"; do rm -f "$state/build-deps-$t.txt"; done
}

remove_build() {
  local dirs=("$root/out") d
  for d in "$root"/src/*/bin "$root"/src/*/obj "$root"/tests/*/bin "$root"/tests/*/obj "$root/.flatpak-builder"; do
    [ -e "$d" ] && dirs+=("$d")
  done
  local existing=()
  for d in "${dirs[@]}"; do [ -e "$d" ] && existing+=("$d"); done
  if [ ${#existing[@]} -gt 0 ]; then
    du -sch "${existing[@]}" 2>/dev/null | tail -1 | sed 's/\ttotal/ of build output/'
    confirm "Delete ${existing[*]}?" && rm -rf "${existing[@]}"
  else
    echo "No build output to delete."
  fi

  if [ -f "$state/flatpak-sdk.txt" ] && command -v flatpak >/dev/null; then
    local sdks
    sdks="$(sort -u "$state/flatpak-sdk.txt" | tr '\n' ' ')"
    if confirm "Uninstall the Flatpak SDK that the REWIND build installed ($sdks)?"; then
      # shellcheck disable=SC2086
      flatpak uninstall --user --noninteractive $sdks || true
      flatpak uninstall --user --noninteractive --unused || true
      rm -f "$state/flatpak-sdk.txt"
    fi
  fi
}

remove_app() {
  if command -v flatpak >/dev/null && flatpak info --user "$app_id" >/dev/null 2>&1; then
    if confirm "Uninstall the REWIND Flatpak?"; then
      flatpak uninstall --user --noninteractive "$app_id"
      [ "$purge" = 1 ] && rm -rf "$HOME/.var/app/$app_id"
      flatpak uninstall --user --noninteractive --unused || true
    fi
  fi

  # The AppImage's app-menu entry (Settings › App menu, or --install). Only one REWIND wrote.
  local data="${XDG_DATA_HOME:-$HOME/.local/share}"
  local desktop="$data/applications/$app_id.desktop"
  if [ -f "$desktop" ] && grep -q '^X-REWIND-Installed-By=REWIND' "$desktop" && confirm "Remove REWIND's app-menu entry ($desktop)?"; then
    rm -f "$desktop" "$data/icons/hicolor/256x256/apps/$app_id.png"
    command -v update-desktop-database >/dev/null && update-desktop-database "$data/applications" 2>/dev/null || true
  fi

  local tools="$HOME/.local/lib/rewind-tools" link
  if [ -d "$tools" ] && confirm "Delete $tools (makemkvcon/mpv from build.sh tools)?"; then
    for link in "$HOME/.local/bin/makemkvcon" "$HOME/.local/bin/mpv"; do
      [ -L "$link" ] && [[ "$(readlink "$link")" == "$tools"/* ]] && rm -f "$link"
    done
    rm -rf "$tools"
  fi

  if [ "$purge" = 1 ] && [ -d "${XDG_CONFIG_HOME:-$HOME/.config}/rewind" ]; then
    confirm "Delete REWIND's settings in ${XDG_CONFIG_HOME:-$HOME/.config}/rewind?" && rm -rf "${XDG_CONFIG_HOME:-$HOME/.config}/rewind"
  fi
  echo "An AppImage is one file: delete REWIND-<version>-x86_64.AppImage wherever you saved it."
}

case "$what" in
  deps) remove_deps "${2:-all}" ;;
  build) remove_build ;;
  app) remove_app ;;
  all) remove_app; remove_build; remove_deps all ;;
  *) sed -n '2,20p' "$0" | sed 's/^# \{0,1\}//'; exit 2 ;;
esac
