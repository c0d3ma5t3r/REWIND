#!/usr/bin/env bash
# Renumbers a show's Season 00 specials 1, 2, 3... in their current order, for specials REWIND
# numbered by TVmaze's list before v0.18.0 (which counts prequels and minisodes a box set doesn't have).
# Renames each .mkv and its .nfo, and sets <episode> in the .nfo. Shows what it would do unless --apply.
#
#   tools/renumber-specials.sh "/path/to/Shows/Doctor Who (2005)/Season 00"          # dry run
#   tools/renumber-specials.sh "/path/to/Shows/Doctor Who (2005)/Season 00" --apply  # rename
#
# With "Both" copies, run it on the lossless library's Season 00 folder too.
set -euo pipefail

folder="${1:?usage: renumber-specials.sh SEASON_00_FOLDER [--apply]}"
apply="${2:-}"
[[ -d "$folder" ]] || { echo "No such folder: $folder" >&2; exit 1; }
cd "$folder"

# Files with S00Exx in their name, by that number.
mapfile -t files < <(for f in *.mkv; do
  [[ -e "$f" ]] || continue
  if [[ "$f" =~ [Ss]00[Ee]([0-9]{1,3}) ]]; then printf '%d\t%s\n' "$((10#${BASH_REMATCH[1]}))" "$f"; fi
done | sort -n -k1,1 | cut -f2-)

[[ ${#files[@]} -gt 0 ]] || { echo "No S00Exx files in $folder"; exit 0; }

# Two passes through temporary names, so S00E13 -> S00E01 never collides with a file still to move.
n=0
declare -a from to
for f in "${files[@]}"; do
  n=$((n + 1))
  new=$(printf '%s' "$f" | sed -E "s/[Ss]00[Ee][0-9]{1,3}/S00E$(printf '%02d' "$n")/")
  from+=("$f"); to+=("$new")
  if [[ "$f" == "$new" ]]; then echo "  keep   $f"; else echo "  rename $f -> $new"; fi
done

[[ "$apply" == "--apply" ]] || { echo; echo "Dry run. Add --apply to rename."; exit 0; }

for i in "${!from[@]}"; do
  f="${from[$i]}"; [[ "$f" == "${to[$i]}" ]] && continue
  mv -n -- "$f" ".renumber-$i.mkv"
  [[ -e "${f%.mkv}.nfo" ]] && mv -n -- "${f%.mkv}.nfo" ".renumber-$i.nfo"
done
for i in "${!from[@]}"; do
  f="${from[$i]}"; new="${to[$i]}"; [[ "$f" == "$new" ]] && continue
  mv -n -- ".renumber-$i.mkv" "$new"
  if [[ -e ".renumber-$i.nfo" ]]; then
    sed -E "s|<episode>[0-9]+</episode>|<episode>$((i + 1))</episode>|" ".renumber-$i.nfo" > "${new%.mkv}.nfo"
    rm -- ".renumber-$i.nfo"
  fi
done
echo "Renumbered ${#from[@]} special(s). Rescan the library in Jellyfin."
