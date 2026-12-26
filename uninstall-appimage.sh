#!/usr/bin/env bash
# Undoes install-appimage.sh, in one run:
#
#   ./uninstall-appimage.sh [--dry-run] [--purge] [--yes]
#
# Each step lists what it will remove and asks first; --yes skips the questions, and --dry-run shows
# everything it would remove (and keep) without changing anything. The steps, which can also be run
# alone as ./uninstall-appimage.sh app|build|deps:
#
#   app    The installed REWIND (~/.local/bin/rewind, removed only if it really is an AppImage) and its
#          app-menu entry and icon (only the entry REWIND wrote), the makemkvcon/mpv that
#          "packaging/build.sh tools" put in ~/.local, and a REWIND Flatpak from an older version.
#          --purge also deletes REWIND's settings (~/.config/rewind) and downloads (~/.cache/rewind). MakeMKV's own files
#          (~/.MakeMKV: beta key, KEYDB.cfg) are shared with MakeMKV and are kept.
#   build  Build output (out/, bin/, obj/), and the Flatpak build cache and SDK an older version of
#          REWIND's build installed.
#   deps   The apt packages REWIND's installs added: the list install-build-deps.sh keeps in
#          ~/.local/state/rewind, and what apt's history (/var/log/apt/history.log*) shows those runs
#          installed. Only those packages are touched. Kept: packages you had before; packages you
#          (or another installer) asked apt for by name; dependencies marked manual since; anything an
#          installed package outside the list depends on or recommends; system packages (essential,
#          required, important, udev, systemd); FUSE (other AppImages need it), the desktop portals and
#          p11-kit; flatpak while Flatpak apps are installed; the .NET SDK, mpv, MKVToolNix, ffmpeg and Tesseract unless you answer
#          yes to their own question. A dry run (apt-get -s) must show apt removing
#          nothing beyond the list, or nothing is removed. It never runs apt autoremove.
set -euo pipefail
root="$(cd "$(dirname "$0")" && pwd)"
state="${XDG_STATE_HOME:-$HOME/.local/state}/rewind"
app_id=io.github.c0d3ma5t3r.REWIND

yes=0
purge=0
dry_run=0
args=()
for a in "$@"; do
  case "$a" in
    --yes|-y) yes=1 ;;
    --purge) purge=1 ;;
    --dry-run|-n) dry_run=1 ;;
    *) args+=("$a") ;;
  esac
done
set -- "${args[@]}"
what="${1:-all}"

confirm() {
  if [ "$dry_run" = 1 ]; then echo "(dry run) would ask: $1"; return 1; fi
  [ "$yes" = 1 ] && return 0
  read -r -p "$1 [y/N] " answer
  [[ "$answer" =~ ^[Yy] ]]
}

# Packages apt installed in runs of install-build-deps.sh for a target, read from apt's history.
# Those runs are "apt-get install -y dotnet-sdk-10.0 ..." with the target's package list after it.
# Prints "<package> auto" for packages apt pulled in as dependencies and "<package> manual" for the
# ones the script asked for.
history_packages() {
  local target="$1" marker
  case "$target" in
    appimage) marker=" meson " ;;
    flatpak) marker=" flatpak-builder" ;;
    source) marker=" mpv udev eject" ;;
  esac
  history_installs | awk -v m="${marker// /_}" '$1 == "ours" && index($2, m) { print $3, $4 }' | sort -u
}

# Every package installed in apt's history: "<ours|other> <commandline-with-spaces-as-_> <pkg> <auto|manual>".
history_installs() {
  local logs=(/var/log/apt/history.log*)
  [ -e "${logs[0]}" ] || return 0
  zcat -f "${logs[@]}" 2>/dev/null | awk '
    /^Start-Date: / { who = "other"; cmd = "_" }
    /^Commandline: / {
      who = (index($0, "apt-get install -y dotnet-sdk-10.0 ") > 0) ? "ours" : "other"
      cmd = $0 " "; gsub(/ /, "_", cmd)
      next
    }
    /^Install: / {
      sub(/^Install: /, "")
      n = split($0, parts, /\), /)
      for (i = 1; i <= n; i++) {
        split(parts[i], w, ":"); split(w[1], v, " ")
        print who, cmd, v[1], (index(parts[i], "automatic") ? "auto" : "manual")
      }
    }'
}

# Reads package names from stdin and prints those that nothing installed outside that set still needs.
# A package stays when an installed package outside the set depends on, pre-depends on or recommends
# it (directly, through a virtual package it provides, or through a package that stays); what stays
# is printed to stderr as "<package> (used by <other>)". One pass over dpkg's database.
prune_still_used() {
  awk '
    FNR == NR { if ($0 != "") cand[$0] = 1; next }
    {
      split($0, f, "\t"); pkg = f[1]
      if (f[2] !~ /^install ok installed/) next
      installed[pkg] = 1
      n = split(f[3], prov, /, */)
      for (i = 1; i <= n; i++) { split(prov[i], w, /[ :]/); if (w[1] != "") provider[w[1]] = provider[w[1]] " " pkg }
      deps[pkg] = f[4] ", " f[5] ", " f[6]
    }
    END {
      # Reverse edges: need[x] lists packages that need x, by name or through what x provides.
      for (p in deps) {
        n = split(deps[p], alts, /, */)
        for (i = 1; i <= n; i++) {
          m = split(alts[i], choice, / *\| */)
          for (j = 1; j <= m; j++) {
            split(choice[j], w, /[ :(]/); d = w[1]
            if (d == "") continue
            if (d in installed) need[d] = need[d] " " p
            if (d in provider) { k = split(provider[d], pp, " "); for (q = 1; q <= k; q++) need[pp[q]] = need[pp[q]] " " p }
          }
        }
      }
      changed = 1
      while (changed) {
        changed = 0
        for (c in cand) {
          k = split(need[c], users, " ")
          for (q = 1; q <= k; q++) if (!(users[q] in cand) && users[q] != c) {
            print c " (used by " users[q] ")" > "/dev/stderr"; delete cand[c]; changed = 1; break
          }
        }
      }
      for (c in cand) print c
    }' - <(dpkg-query -W -f='${Package}\t${Status}\t${Provides}\t${Depends}\t${Pre-Depends}\t${Recommends}\n' 2>/dev/null) | sort -u
}

remove_deps() {
  # appimage is what install-appimage.sh records; flatpak and source are from older versions of REWIND.
  local targets=(appimage flatpak source)
  command -v dpkg-query >/dev/null && command -v apt-get >/dev/null || { echo "No apt here; nothing to remove."; return 0; }

  local work
  work="$(mktemp -d)"
  trap 'rm -rf "$work"' RETURN

  # 1. Candidates: what REWIND's install runs added for these targets (state list + apt history).
  local t
  : > "$work/candidates"; : > "$work/others"; : > "$work/auto"
  for t in appimage flatpak source; do
    if [[ " ${targets[*]} " == *" $t "* ]]; then
      [ -f "$state/build-deps-$t.txt" ] && cat "$state/build-deps-$t.txt" >> "$work/candidates"
      history_packages "$t" | tee -a "$work/auto" | awk '{ print $1 }' >> "$work/candidates"
    else
      { [ -f "$state/build-deps-$t.txt" ] && cat "$state/build-deps-$t.txt"; history_packages "$t" | awk '{ print $1 }'; } >> "$work/others" || true
    fi
  done
  awk '$2 == "auto" { print $1 }' "$work/auto" | sort -u > "$work/pulled-in"
  sort -u -o "$work/candidates" "$work/candidates"
  # Packages something other than REWIND asked apt for by name (you, or another program's installer).
  history_installs | awk '$1 == "other" && $4 == "manual" { print $3 }' | sort -u > "$work/user-asked"
  apt-mark showmanual 2>/dev/null | sort -u > "$work/manual"

  local p reason keep=() remove=()
  : > "$work/set"
  while read -r p; do
    [ -n "$p" ] || continue
    dpkg-query -W -f='${Status}' "$p" 2>/dev/null | grep -q '^install ok installed' || continue
    reason=""
    if grep -qx "$p" "$work/others"; then reason="another REWIND build needs it"
    elif grep -qx "$p" "$work/user-asked"; then reason="installed by name outside REWIND"
    elif grep -qx "$p" "$work/pulled-in" && grep -qx "$p" "$work/manual"; then reason="marked as manually installed since"
    elif [ "$p" = flatpak ] && command -v flatpak >/dev/null && [ -n "$(flatpak list --app --columns=application 2>/dev/null)" ]; then reason="Flatpak apps are installed"
    else
      case "$p" in
        udev|systemd|systemd-*|libc6|libc-bin|dbus|dbus-*|sudo|apt|dpkg|libgcc-s1|libstdc++6|ca-certificates) reason="part of the system" ;;
        # AppImages (REWIND's too) mount themselves with FUSE; desktop apps use the portals and p11-kit.
        fuse|fuse3|libfuse2*|libfuse3-*|xdg-desktop-portal*|p11-kit|p11-kit-modules) reason="shared by AppImages and desktop apps" ;;
      esac
      if [ -z "$reason" ]; then
        case "$(dpkg-query -W -f='${Essential} ${Priority}' "$p" 2>/dev/null)" in
          yes*|*required|*important) reason="essential or required by the system" ;;
        esac
      fi
    fi
    if [ -n "$reason" ]; then keep+=("$p ($reason)"); else echo "$p" >> "$work/set"; fi
  done < "$work/candidates"

  # 2. Keep anything still used: a candidate that an installed package outside the set depends on or
  #    recommends stays, and so does what it depends on.
  prune_still_used < "$work/set" > "$work/next" 2> "$work/used"
  mv "$work/next" "$work/set"
  while read -r p; do keep+=("$p"); done < "$work/used"

  # 3. Tools you may use yourself (the .NET SDK for other projects, mpv as a player, MKVToolNix, ffmpeg, Tesseract): ask about them on
  #    their own, default keep. What they need then stays too.
  local tools_re='^(dotnet-sdk-[0-9.]+|mpv|mkvtoolnix|ffmpeg|tesseract-ocr|tesseract-ocr-eng)$' tools
  tools="$(grep -E "$tools_re" "$work/set" | tr '\n' ' ' || true)"
  if [ -n "$tools" ]; then
    if [ "$yes" = 1 ] || [ "$dry_run" = 1 ] || ! confirm "Also remove ${tools% }, if you don't use them for anything else?"; then
      for p in $tools; do keep+=("$p (you may use it yourself; remove it with apt if not)"); done
      grep -vE "$tools_re" "$work/set" > "$work/next" || true
      prune_still_used < "$work/next" > "$work/set" 2> "$work/used"
      while read -r p; do keep+=("$p"); done < "$work/used"
    fi
  fi
  mapfile -t remove < "$work/set"

  [ ${#keep[@]} -eq 0 ] || { echo "Kept:"; printf '  %s\n' "${keep[@]}"; }
  if [ ${#remove[@]} -eq 0 ]; then
    echo "No build packages to remove for: ${targets[*]}."
  else
    # 4. Dry run: apt must not remove anything beyond this list. If it would, stop.
    local extra
    extra="$(apt-get -s remove --no-auto-remove "${remove[@]}" 2>/dev/null | awk '/^Remv /{ print $2 }' | grep -vxFf "$work/set" || true)"
    if [ -n "$extra" ]; then
      echo "Stopped: removing these would also remove $(echo "$extra" | tr '\n' ' ')." >&2
      echo "Nothing was removed." >&2
      return 1
    fi
    echo "Build packages to remove (${#remove[@]}): ${remove[*]}"
    if [ "$dry_run" = 1 ]; then echo "(dry run: nothing removed)"; return 0; fi
    if confirm "Remove them?"; then
      local flag=()
      [ "$yes" = 1 ] && flag=(-y)
      sudo apt-get remove --no-auto-remove "${flag[@]}" "${remove[@]}"
      echo "If apt mentions packages that are \"no longer required\", those were left alone on purpose:"
      echo "they are not on REWIND's list. Review them yourself before any apt autoremove."
    else
      return 0
    fi
  fi
  [ "$dry_run" = 1 ] || for t in "${targets[@]}"; do rm -f "$state/build-deps-$t.txt"; done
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
  # The AppImage install-appimage.sh installed. Only removed if it really is an AppImage (magic bytes AI\x02).
  local installed="${REWIND_INSTALL_DIR:-$HOME/.local/bin}/rewind"
  if [ -f "$installed" ] && [ "$(dd if="$installed" bs=1 skip=8 count=3 2>/dev/null | od -An -tx1 | tr -d ' ')" = 414902 ] &&
     confirm "Remove the installed REWIND ($installed)?"; then
    rm -f "$installed"
  fi

  # A REWIND Flatpak from an older version.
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
  if [ "$purge" = 1 ] && [ -d "${XDG_CACHE_HOME:-$HOME/.cache}/rewind" ]; then
    confirm "Delete REWIND's cache (downloaded subtitles) in ${XDG_CACHE_HOME:-$HOME/.cache}/rewind?" && rm -rf "${XDG_CACHE_HOME:-$HOME/.cache}/rewind"
  fi
  echo "A downloaded AppImage is one file: delete REWIND-<version>-x86_64.AppImage wherever you saved it."
}

case "$what" in
  deps) remove_deps ;;
  build) remove_build ;;
  app) remove_app ;;
  all) remove_app; remove_build; remove_deps ;;
  -h|--help|help) sed -n '2,25p' "$0" | sed 's/^# \{0,1\}//' ;;
  *) sed -n '2,25p' "$0" | sed 's/^# \{0,1\}//'; exit 2 ;;
esac
