# REWIND

**REWIND Extracts, Writes, Indexes, Names & Decodes.** A Linux desktop app for playing and ripping
Blu-rays and DVDs from a USB or internal drive, written in C# with .NET 10 and Avalonia 12.

REWIND wraps existing tools rather than doing its own decryption: `makemkvcon` (robot mode) scans and
rips, `mpv` with libbluray and libmmbd plays. Every tool runs as a child process whose output is parsed
into progress and status. Rips are MKV, lossless or a smaller HEVC copy made with `HandBrakeCLI` (or
both), named for Jellyfin (Plex reads the same layout).

REWIND is for discs you own.

![Drives screen](docs/screenshots/drives.png)

The **Drives** screen lists every optical drive on the left with its disc and rip progress. The chosen
disc is on the right with its titles; choosing a title shows its audio and subtitle tracks, with the ones
a rip would skip crossed out.

## Status

| Milestone | State |
| --- | --- |
| 1. Shell and drives: window, navigation, Settings, drive list (USB/internal, disc type) | Done |
| 2. Rip: makemkvcon scan and rip with progress, Jellyfin naming for movies and TV, rip queue | Done |
| 3. Packaging: AppImage on GitHub releases, one-script install from a clone | Done |
| Auto-rip: one worker per drive, rip on insert, eject when done, review list, scratch folder | Done |
| 4. Play: Player screen controlling mpv over IPC (discs and files), Library with ffprobe | Done |
| 5. Updates and keys: version checks with changelogs, beta key countdown, KEYDB.cfg status | Done |
| TV episodes: one MKV per episode, episode titles from TVmaze, split one long title at chapters | Done |
| Episode check: compare each disc's subtitles with known ones before saving | Done |
| Skip check: find skips and damage in each saved file, repair from the Library | Done |
| 6. Transcode: save lossless, a smaller HEVC copy, or both | Done |
| 7. Burn, 8. Embedded video, 9. 4K UHD | Planned |

There is no self-update: REWIND is installed by hand from this repository's releases, and it never
needs a GitHub token.

## The Rip screen

The left side lists the drives, then every disc by box set with its state: reading, check names, encoding,
saved. Click one to see it on the right: the titles and names to choose for a disc you rip by hand, the
names to check for one that was read, or its progress and episodes. The list is kept when REWIND restarts.
**Clear finished** takes saved, failed, cancelled and interrupted discs off it; their files stay.

Once a disc is read, stopping never loses the read: close REWIND during an encode and it carries on at the
next start, from the first file not yet saved. **Stop** keeps the read files until **Resume** (also after a
restart) or **Delete files**. The disc isn't needed. The file being encoded starts again from its beginning.

## Auto-rip and the review list

![Rip screen with auto-rip on and a disc whose names wait to be checked](docs/screenshots/auto-rip-review.png)

One drive reads one disc at a time, and its read speed is the limit, so the way to back up a pile of
discs faster is more drives. The rip queue keeps one worker per drive: each drive rips its own disc and
all drives run in parallel (Settings › Drives can cap how many).

**Auto-rip**, the switch at the top right of the Rip screen, reads every video disc as soon as it is inserted
and ejects it when done, as **Movies** (named from the disc label) or as one **TV show**. For a TV show,
open **Options**, type the series (and year or IMDb id), set the season and episode the first disc starts at, and insert
the discs in order: each disc's episodes are found (play-all titles left out, one long title split at
chapters), numbered along TVmaze's airing order (into the next season, specials in Season 00), and
**Next episode** moves past them so the next disc carries on. The show and next episode are kept in
Settings, so a season can be ripped over several days.

Reading a disc doesn't depend on its names, so names never hold up the drive: each disc's files wait,
unnamed, marked **Check names** in the list (the review list) with the suggested names. Check them, edit anything (movie or TV,
titles, season and episode numbers), then **Save** (or **Save all**). Saving splits, encodes and copies
in the background as any rip does. The list survives a restart: the files and their notes wait in a
hidden `.rewind-partial` folder in the library.

A disc is marked for a look when:

| What can go wrong | What REWIND does |
| --- | --- |
| An episode's length doesn't match TVmaze | Names the episode and both lengths |
| The first title is as long as a special that aired just before (or a long season opener) | Suggests the special, and names the episode it could be |
| A special as long as a regular episode aired just before one on the disc | Numbers it as the regular episode, and names the special it could be |
| No TVmaze match | Numbers the episodes in order, without titles |
| A disc of the box set before it hasn't been read (it is disc 3, and disc 2 is missing) | Says so, and numbers it on from that disc once it is read |
| Discs put in at the same moment whose labels don't say which comes first | Says so |
| An episode another disc of the box set already has | Names that disc |
| The disc label names another season ("…_S2_…") | Says so |
| The disc label doesn't look like the series (another show mid-run) | Says so, and doesn't move **Next episode** on |
| A movie in a TV run (no episodes found) | Suggests a movie, reads the main feature, doesn't move **Next episode** on |
| A TV disc in a movie run (3+ episode-length titles) | Reads the episodes too, so it can be saved as TV |
| One long title split at chapters | Asks you to check the count |
| A disc label that names nothing ("DVD_VIDEO") in a movie run | Asks for the movie's name |
| The same disc inserted again | Skips it (turn auto-rip off to rip it again by hand) |

**With several drives**, it doesn't matter which disc is read first. Discs whose labels end in a disc number
("…_D1", "…_DISC_2") are numbered in that order: a disc waits while an earlier one is still being scanned in
another drive, and one that goes in late, or again after a failed read, gets its own place, with the waiting discs
after it numbered on from it. Discs without a number in the label go by when they were inserted, so insert those
one after another. Discs that are already saved are never renamed.

**Out of order, and ripped again.** A disc that goes in before the disc in front of it (disc 3 before disc 2)
starts that many discs further on, at as many episodes a disc as the box set's other discs hold. That is a
guess, so the disc waits under **Check names**: the [episode check](#episode-check) confirms or corrects it, and
when disc 2 goes in, disc 3 is numbered on from it. REWIND also remembers the episodes each TV disc was saved
as (in `~/.local/state/rewind/ripped-discs.json`). The same disc put in again, after its files were deleted, in
a later session, or without a disc number in its label, gets those episodes again, and the next disc still
follows the last one. Discs saved before count too, so the box set's order is known after **Clear finished**
or a restart. A start you typed always wins.

When names and episodes don't line up, correct what is wrong (the series, or the number of the first wrong
episode) and press **Re-check**. It looks the show up on TVmaze again, keeps the numbers you typed and the
episodes confirmed by their subtitles, numbers and names the other rows to follow on, and compares the
subtitles again when the [episode check](#episode-check) is set up. A changed series gets its own year and
IMDb id. It uses the files already read, so the disc isn't needed, and nothing is saved until you press **Save**.

If one disc's numbers were wrong, fix them and press **Renumber next discs**:
the TV discs after it on the list, and the next disc to be inserted, are numbered on from it. Changing
the series clears its year and IMDb id, so an id is never carried over to another show.

**Save clear matches automatically** (off by default) saves any disc with nothing marked straight away,
so only the marked ones wait. A wrong order between episodes of the same length can't be seen from their
lengths; the [episode check](#episode-check) sees it, so set that up before turning this on.

Turn auto-rip off to choose titles and names for each disc yourself, as before.

- Parallel makemkvcon processes get `--noscan`, so each one opens only its own drive, and they start a
  few seconds apart.
- A **scratch folder** on a fast local disk is optional: rips are written there and copied to the
  library (a NAS, say) in the background while the drive starts the next disc.
- Limits are the drives' read speed, USB bandwidth (two drives can fill a USB 2 port; use USB 3 or
  separate ports), and the disk being written to.

## Player and Library

![Player screen](docs/screenshots/player.png)

The **Player** plays the disc in the selected drive (Blu-ray: the longest title; DVD: the disc's main
title) or any video file, in mpv's own window, which you can put full screen on any monitor. REWIND
controls it over mpv's JSON IPC socket: pause, seek bar, −10/+30 s, the chapter list down the left and
previous/next chapter, audio track, subtitles (or off) and volume, all following what mpv reports, so mpv's own keys
work too. Blu-ray keys come from MakeMKV's libmmbd through libbluray. A drive that is ripping can't be
played until its rip is done.

![Library screen](docs/screenshots/library.png)

The **Library** shows your Movies and Shows folders as covers, each in its own section, one cover per
movie or series, recognised from their Jellyfin names (movies, extras, episodes), with a search box. The
chosen one is beside the covers: a series lists its episodes by season, with their names when the file
names have them. The chosen file's length, picture, audio and subtitle languages and chapters are read
with `ffprobe`, which the AppImage includes (under `dotnet run`, install ffmpeg; without it the list still
works, without those details). **Play** opens it in the Player and the folder button opens its folder in
your file manager. Half-written rips are never listed.

## TV episodes

![TV episodes on the Rip screen](docs/screenshots/tv-episodes.png)

Choose **TV show** on the Rip screen and REWIND finds the episodes and saves each one as its own MKV,
named so Jellyfin matches it:

```
Shows/Dr Who [imdbid-tt12345]/Season 01/RoseS01E01.mkv
Shows/Dr Who [imdbid-tt12345]/Season 01/TheEndoftheWorldS01E02.mkv
```

- **Finding episodes:** most TV DVDs keep each episode in its own title. REWIND checks the titles of
  similar length, in disc order, and leaves out the "play all" title (one as long as the episodes
  together), menus, extras and duplicate titles. Once the show was looked up, its usual length on TVmaze
  tells episodes from extras. A feature-length episode is kept when "play all" is exactly as long as the
  episodes with it. A title that is neither, such as a 28-minute one among 42-minute episodes, isn't read,
  and the disc's card says so. **Detect episodes** runs it again.
- **Two episodes in one title:** a two-parter shown in one go is saved as one file with both numbers,
  `S04E25-E26`, which Jellyfin shows as one entry. REWIND does this by itself when the title is twice as
  long and TVmaze names the episodes as parts, "(1)" and "(2)". Otherwise type both numbers in the
  Episode box: `25-26`. The next disc goes on from the second one.
- **One long title:** some discs hold all the episodes in one title. Set **Episodes in this title**
  and REWIND rips it once, then splits it at the chapter marks nearest each equal share of the
  running time, with `mkvmerge` (MKVToolNix, inside the AppImage). Cuts fall on chapter marks, so
  nothing is re-encoded.
- **Episode titles:** **Look up titles** fills them in for the season from
  [TVmaze](https://www.tvmaze.com/) (no account or key; data CC BY-SA), and also the year and IMDb id
  if they are empty. Every title can be edited, or left empty for `Dr Who S01E03.mkv`.
- **Discs that cross seasons:** every episode has its own season and episode number. Set the first
  one (say season 1, episode 13) and, after **Look up titles**, the rest follow TVmaze's
  airing order: into the next season, and through a special when a title is the special's length.
  The first title is always the season and episode you typed.
  A title whose length is far from TVmaze's runtime is flagged. Every number and title can be edited.

  ![A disc that runs from series 1 into series 2](docs/screenshots/tv-span.png)

- **Specials** (season 0) are saved in `Season 00`, numbered in airing order, with an `.nfo` beside
  them that says where they aired (`<airsbefore_season>2</airsbefore_season>`). With "Display specials
  within their series they aired in" on (Jellyfin Dashboard › Libraries › Display), Jellyfin plays
  The Christmas Invasion between S01E13 and S02E01. Specials' numbers differ between metadata sources,
  so check one against Jellyfin's if it matches the wrong special.
- **IMDb id:** adds `[imdbid-tt…]` to the series folder, so Jellyfin matches the right show.
- **File names:** `RoseS01E01.mkv` by default. Settings can switch to Jellyfin's documented style,
  `Dr Who S01E01 Rose.mkv`. Jellyfin reads the season and episode from either.
- **The drive reads each disc once, front to back.** Episodes are ripped one after another, never two
  reads from the same drive at once, which would make it seek back and forth: slower, and harder on
  the drive. Splitting and saving each episode run in the background while the drive reads the next
  one, and several drives still rip in parallel.

## Skip check

![An episode that skips, with Repair beside Check for skips](docs/screenshots/skip-check.png)

A scratched or dirty disc can leave holes in a rip: makemkvcon reports the sectors it couldn't read,
leaves them out and carries on, so the file jumps ahead there in every player. REWIND checks each file
as it is saved: ffprobe (in the AppImage) decodes it once at low priority, about half a minute for a DVD
episode, and looks for the timestamps jumping ahead or back, damaged pictures, and a file shorter than
the disc's title. A smaller copy is checked again after HandBrake made it, so damage from the disc can be
told from damage from the encode. Damaged files are still saved; the disc then shows **Saved · skips**,
with where each file skips and how many spots on the disc couldn't be read.
**Settings › Drives › Check each file for skips** turns it off.

Files saved before this check, or by other means, are checked from the Library: choose a movie or a
season and press **Check for skips**. Files that skip are marked in the list. For one of them:

- **Rip the disc again**, after cleaning it, when the drive couldn't read part of it. That is the only way
  to get the missing part back, and a different drive sometimes reads what another can't.
- **Repair** makes a clean copy with HandBrake at a constant frame rate: gaps are closed up and damaged
  pictures smoothed over, so it plays straight through. What was missing stays missing, and the copy is
  HEVC (with the quality settings of the smaller copies). The damaged original moves to the library's hidden
  `.rewind-originals` folder, which holds `.ignore` and `.plexignore` files so Jellyfin and Plex skip it,
  until you delete it.

Checks are kept in `~/.local/state/rewind/video-checks.json`; a file that changes counts as unchecked.

## Episode check

![Three episodes confirmed by their subtitles and one that is another episode](docs/screenshots/episode-check.png)

A disc doesn't say which episodes are on it, but its subtitles hold their dialogue. After a TV disc is
read, by auto-rip or by hand, REWIND reads each episode's English subtitles and compares the wording with
that episode's subtitles on [OpenSubtitles](https://www.opensubtitles.com/). The disc shows
**Checking subtitles** meanwhile, and the drive carries on with the next one. Each episode is then:

| Shown | Meaning |
| --- | --- |
| Confirmed by subtitles | The dialogue is that episode's. |
| The subtitles are from S01E05 … | It is another episode. The disc waits under **Check names**; **Use matched episodes** corrects the numbers and titles. |
| The subtitles don't match this episode | It is neither the suggested episode nor one REWIND could find near it. The disc waits. |
| Only half of this title matches S01E05 | A long title that may hold two episodes. The disc waits if its length is in doubt; type both numbers if it does. |
| Its subtitles were read too poorly to tell | More than half of the words were misread and nothing matched. It counts as not checked. |
| A note that it couldn't be compared | No English subtitles on the disc, none known for the episode, no downloads left today, or no network. It counts as not checked, and the disc is saved or held as it would be without the check. |

Discs don't always store their episodes in the order they aired. When every row clearly matches a different
episode, REWIND fills in those numbers and titles by itself. The disc still waits for your OK, unless
**Save clear matches automatically** is on. It never changes a number you typed, and leaves the names alone
when any row has no match.

When every episode on a disc is confirmed, its length warnings no longer hold it: with **Save clear matches
automatically** on, it is saved. A disc ripped by hand is saved after the check unless something doesn't match.
[**Re-check**](#auto-rip-and-the-review-list) runs the check again.

To set it up (without a key, nothing is checked):

1. Make a free account on opensubtitles.com and create an API key (a "consumer") there;
   **Settings › Episode check › Get a key** opens the page.
2. Paste the key in **Settings › Episode check** and press **Save and test**.
3. Optional: add the account's user name (not its email address) and password. Signed in, a free account gets about 20 downloads a
   day instead of 5. Each episode is downloaded once and kept in `~/.cache/rewind/subtitles`. A disc
   with a mismatch uses up to 6 more to look at the episodes around it.

The key and password are kept unencrypted in `~/.config/rewind/opensubtitles.json`, which only your user
can read, so use a password you use nowhere else. Only the series' IMDb id or name, the episode's
number and its title are sent; the disc's subtitles stay on your computer.

DVD and Blu-ray subtitles are pictures. REWIND decodes them itself and reads the text with
[Tesseract](https://github.com/tesseract-ocr/tesseract), which the AppImage includes. The match counts shared
three-word runs and ignores timing, so misread words matter little. The log on the Rip screen lists the best
scores of each episode and how much of its text was readable.

## Lossless, smaller, or both

![Rip screen with the three save choices](docs/screenshots/rip-output.png)

The Rip screen (and Settings, for auto-rip) chooses what a rip saves:

- **Lossless:** the disc's video and audio as they are. Biggest: 20–40 GB for a Blu-ray movie.
- **Smaller copy:** HEVC made by HandBrakeCLI, which the AppImage includes. Aimed at the smallest file
  that still looks like the disc: a Blu-ray movie is often 4–10 GB, a DVD about half its rip.
- **Both:** the smaller copy goes in Movies or Shows; the lossless one goes, under the same name, in
  **Movies (lossless)** or **Shows (lossless)** beside them (Settings can pick other folders). Add
  those as their own Jellyfin libraries, or leave them out: Jellyfin can group two versions of a movie
  but not of an episode, so separate folders keep anything from showing twice.

The settings, chosen for size first without visible loss:

| | |
| --- | --- |
| Video | x265, 10-bit (smaller at the same quality, and no banding in dark scenes), preset `slow`, constant quality RF 21 for Blu-ray and RF 20 for DVD (Settings can change both, and the preset). Black bars are cropped. |
| Audio | Every track. Dolby Digital, E-AC-3, DTS, AAC are copied as they are; lossless tracks (TrueHD, DTS-HD MA, PCM), often 3–5 GB, become Opus with the same channels. |
| Subtitles, chapters | All kept, none burned in. |
| DVD | Telecined film is restored to 24 frames a second and interlaced video deinterlaced, only where found. |

x265 at `slow` uses every CPU core and takes time: a Blu-ray movie often takes 2–5 hours on a desktop CPU, a DVD well under an hour.
The drive doesn't wait for it: the disc is read first, then the encode runs in the background while
the next disc rips. One encode runs at a time, since two would each run half as fast. HEVC software
encoding was chosen over NVENC (faster, but about 30% bigger at the same quality) and AV1 (a little
smaller, but slower and not playable on some TVs).

## Updates and keys

![Updates screen](docs/screenshots/updates.png)

The **Updates** screen compares what REWIND is built with (MakeMKV, mpv, libbluray, HandBrake and
Avalonia, pinned in `packaging/*/versions.env`) with their latest releases, once a day or on
**Check now**, and shows the release notes of every newer version beside the list. The menu shows how many are newer.
It uses only public sources that need no account: GitHub's releases API, libbluray's ChangeLog on
code.videolan.org and makemkv.com's download page. REWIND doesn't update itself (it has no GitHub
token, by choice): newer libraries arrive with the next REWIND release.

The top of the screen counts down the MakeMKV beta key (the forum post says until when it is valid, and
REWIND fetches the next one by itself) and shows the installed KEYDB.cfg (disc count, date, SHA-256),
with **Update keys** to check both straight away.

## Install

REWIND is an AppImage, with makemkvcon, mpv and the other tools it uses inside. There are two ways to get it. The commands are
for Ubuntu 24.04 or newer and Debian 13 or newer. Either way, REWIND keeps the MakeMKV beta key and the
English KEYDB.cfg current by itself.

### 1. Download the AppImage

Download `REWIND-<version>-x86_64.AppImage` from this repository's [Releases](../../releases), then:

```sh
chmod +x REWIND-<version>-x86_64.AppImage
./REWIND-<version>-x86_64.AppImage --install   # optional: add it to the app (start) menu
./REWIND-<version>-x86_64.AppImage
```

`--install` (or Settings › Advanced) adds a menu entry that points at the AppImage where it is now, so
move it to its final place first (for example `~/Applications`). `--uninstall` removes the entry. To
update, download the newer release and do the same again.

### 2. Clone the repository and run `install-appimage.sh`

```sh
git clone https://github.com/c0d3ma5t3r/REWIND.git && cd REWIND
./install-appimage.sh
```

That one script does everything:

1. installs the build packages with apt: the .NET 10 SDK and the packages in `packaging/deps/apt.txt`
   (sudo asks for your password). Packages you already had are left alone, and the new ones are noted
   so the uninstall can remove exactly those;
2. builds the AppImage, compiling MakeMKV and mpv 0.42.0 with libbluray 1.5.2 from pinned, checksummed
   sources (the first build takes about 10 minutes, later ones reuse `out/` and rebuild only what a new version changed);
3. installs it as `~/.local/bin/rewind` and adds REWIND to the app menu.

To update, `git pull` and run `./install-appimage.sh` again. On distributions without apt, install the
packages in `packaging/deps/apt.txt` and the .NET 10 SDK yourself, then run the script.

### Uninstall and clean up

```sh
./uninstall-appimage.sh --dry-run   # shows everything it would remove, and what it keeps, without changing anything
./uninstall-appimage.sh             # removes it, asking before each step (--yes skips the questions)
```

One run undoes `install-appimage.sh`, in three steps that can also be run alone
(`./uninstall-appimage.sh app`, `build` or `deps`):

- **`app`:** the installed `~/.local/bin/rewind` (only if it really is an AppImage), REWIND's own
  app-menu entry and icon, and the makemkvcon/mpv from `packaging/build.sh tools`. `--purge` also
  deletes the settings in `~/.config/rewind` and the subtitles in `~/.cache/rewind`. MakeMKV's files in `~/.MakeMKV` (beta key, KEYDB.cfg)
  are shared with MakeMKV and are kept.
- **`build`:** build output in the clone: `out/`, `bin/`, `obj/`.
- **`deps`:** the build packages, and only the ones REWIND's installs added: the list
  `install-build-deps.sh` keeps in `~/.local/state/rewind/`, and what apt's history (`/var/log/apt/history.log*`) shows those runs
  installed, dependencies included. It keeps, and lists, any of them that something else may need:
  - packages you had before, and packages you (or another installer) later asked apt for by name;
  - anything an installed package outside the list depends on or recommends, and what that needs;
  - system packages (essential, required or important priority, udev, systemd), FUSE (every AppImage
    needs it to start), the desktop portals and p11-kit;
  - `flatpak`, while any Flatpak app is installed;
  - the .NET SDK, mpv, MKVToolNix, ffmpeg and Tesseract, unless you answer yes to their own question (you may use them yourself).

  Before removing anything it asks apt for a dry run (`apt-get -s remove`); if apt would remove even
  one package beyond the list, it stops and removes nothing. It never runs `apt autoremove`.
- **Older versions:** `app` also removes a REWIND Flatpak, and `build` the Flatpak build cache and SDK,
  if an older version of REWIND left them.
- **A downloaded AppImage** is one file: run it with `--uninstall` if you added a menu entry, then
  delete it.

### Blank window

If REWIND's window goes blank (only the title bar shows) after the screen was locked, the graphics
driver lost the window's OpenGL surface; NVIDIA on X11 does this. REWIND draws with the CPU by default
to avoid it. **Settings › Advanced** can switch to the graphics card, and `REWIND_RENDERING=gpu`
or `software` overrides that setting for one run. Each run logs to `~/.local/state/rewind/rewind.log`
(the run before in `rewind.log.1`), including any error that left no window to read it in.

### Drive access

- **sg kernel module:** MakeMKV reaches drives through the Linux SCSI generic driver, so the `sg`
  module must be loaded. `ls /dev/sg*` shows one node per drive when it is. If it isn't, REWIND shows
  the fix: `sudo modprobe sg`, plus `echo sg | sudo tee /etc/modules-load.d/sg.conf` to load it at every start.
- **Drive permissions:** you need to be in the `cdrom` group (Debian, Ubuntu) or `optical` (Arch).
  REWIND shows a banner with the fix if it can't open a drive.
- **DVD region:** most drives are region-locked (RPC-2). A drive with no region set, or set to a
  different region, refuses region-coded DVDs, and makemkvcon reports "MEDIA REGION CODE IS
  MISMATCHED". REWIND shows this as a region error. To set the drive's region, run
  `sudo apt install regionset`, then `sudo regionset /dev/srN`. A drive allows only a few changes
  (usually 5), and the last one is permanent. REWIND never changes the region itself.
- **Troubleshooting:** `rewind makemkvcon -r info disc:9999` and `rewind mpv --version` (or the same
  with the downloaded `./REWIND-<version>-x86_64.AppImage`) run the AppImage's bundled tools directly.

## Development

```sh
./packaging/install-build-deps.sh            # .NET 10 SDK and the build packages
./packaging/build.sh tools mpv                # optional: makemkvcon and mpv into ~/.local/bin
dotnet run --project src/Rewind.App
dotnet test --solution REWIND.slnx
tools/fake-drives/run.sh                      # fake drives and makemkvcon, no hardware. REWIND_FAKE_TWO_DISCS=1: two discs
tools/fake-drives/boxset/simulate.py       # auto-rip a fake box set in three drives and check every episode (needs Xvfb)
```

Under `dotnet run`, REWIND uses `makemkvcon`, `mpv`, `mkvmerge`, `mkvextract` and `tesseract` from your PATH (or the paths set in Settings).
Your distribution's mpv works for files and DVDs; Blu-ray playback needs mpv with libbluray plus
MakeMKV's libmmbd, which `build.sh tools mpv` provides. The packaging scripts:

| Script | What it does |
| --- | --- |
| `install-appimage.sh` | Runs `install-build-deps.sh` and `build.sh`, then installs the AppImage (see Install). |
| `packaging/install-build-deps.sh` | Installs the .NET 10 SDK and `packaging/deps/apt.txt` (apt), noting new packages for the uninstall. |
| `packaging/build.sh` | `publish.sh`, then `build-appimage.sh`: the AppImage in `out/`. `build.sh tools [mpv]` is the development tools above. |
| `packaging/publish.sh` | Builds the app as a self-contained linux-x64 program in `out/publish` (no .NET needed to run it). |
| `packaging/makemkv/build.sh` | Downloads MakeMKV from makemkv.com, checks it against `makemkv/versions.env`, and builds it. See `makemkv/README.md` for the license. |
| `packaging/mpv/build.sh` | Builds mpv 0.42.0, libbluray 1.5.2, libdvdcss and libplacebo from pinned tags (`mpv/versions.env`). |
| `packaging/ensure-stage.sh` | Runs one of the three `build.sh` scripts above, unless `out/` already has that build. Rebuilds when its `versions.env` or `build.sh` changes. |
| `packaging/build-appimage.sh <version>` | Packs out/publish, MakeMKV, mpv, MKVToolNix (mkvmerge, mkvextract) and Tesseract into `out/REWIND-<version>-x86_64.AppImage`. Downloads appimagetool once. |
| `uninstall-appimage.sh` | Removes the installed app, build output and build packages (see Uninstall). |

## Releases

`.github/workflows/release.yml` runs on every push to `main`. It builds and tests. When the
`<Version>` in `Directory.Build.props` has no GitHub release yet, it also builds the AppImage with the
same scripts `install-appimage.sh` uses, and publishes it as release `v<Version>`. To ship,
bump `<Version>` in the PR. Workflow artifacts are kept for one day. Release files stay until deleted.

## How it works

```
src/Rewind.Core          services, no UI
  Processes/             ProcessRunner: the one place child processes start (cancel, log, line callbacks)
  Drives/                /sys/class/block/sr* + udevadm info; DriveMonitor polls every 2 s and
                         rescans at once on `udevadm monitor` events (polling also works in a sandbox)
  Ripping/MakeMkv/       robot-mode parser (CINFO/TINFO/SINFO, PRGV/PRGT/PRGC, MSG), MakeMkvRipper
  Ripping/               IDiscRipper, RipPlanner (titles -> Jellyfin paths, OutputPlan), RipQueue,
                         EpisodeDetector, MkvSplitter (mkvmerge --split chapters:…)
  Transcode/             HandBrakeEncoder (HandBrakeCLI: x265 10-bit, progress from its status line)
  Naming/                JellyfinNamer: movies, editions, IMDb ids, extras, episodes, Season 00
  Metadata/              TvMazeClient (episodes by series name or IMDb id), EpisodeGuide (airing
                         order with specials; matches disc titles by length)
  Subtitles/             VobSubFile and PgsFile (subtitle pictures), DiscSubtitleReader (mkvextract, tesseract),
                         OpenSubtitlesClient, DialogueMatcher, EpisodeChecker
  Playback/              MpvIpcClient (JSON IPC over a Unix socket), MpvPlayer (start, observe, control)
  Library/               LibraryScanner (Jellyfin layout), MediaProbe (ffprobe JSON)
  Updates/               PinnedVersions, release sources and parsers, UpdateChecker
  Settings/, Keys/, Tools/
src/Rewind.App           Avalonia UI, CommunityToolkit.Mvvm view models
tests/Rewind.Core.Tests  xUnit v3, parsers tested against captured tool output in Fixtures/
```

- **Main feature:** the longest title (larger size breaks a tie). Titles under 10 minutes are hidden
  unless you ask for them.
- **Rips:** `makemkvcon -r --progress=-same mkv dev:/dev/srN <title> <dir>`, into a hidden
  `.rewind-partial/` folder inside the library root, then moved to the final name, so Jellyfin never
  scans a half-written file. Before starting, REWIND checks free space and that no target exists.
- **Names:** `Movies/Movie (2010)/Movie (2010).mkv`, other titles in `extras/`;
  `Shows/Series (2018)/Season 01/TitleS01E01.mkv` (or `Series S01E01.mkv` without a title), numbered
  in disc order from the first episode.
  Names are cleaned for SMB/NFS shares (`:` becomes ` -`, `* ? " < > |` are dropped).
- **Tracks:** MakeMKV picks tracks with its own selection rule. The Rip screen shows which audio and
  subtitle tracks your preferred languages keep, and Settings shows a matching MakeMKV rule to paste
  into MakeMKV's preferences.
- **Keys:** at start-up REWIND fetches MakeMKV's public beta key from the
  [MakeMKV forum](https://forum.makemkv.com/forum/viewtopic.php?t=1053) (at most daily) into
  `~/.MakeMKV/settings.conf`, never replacing a purchased key. It also checks the **English** KEYDB.cfg
  on the [FindVUK Online Database](https://fvonline-db.bplaced.net/) daily: the download's SHA-256 is
  compared with the installed file, and only a changed file that passes the KEYDB format check is
  installed, to `~/.MakeMKV/KEYDB.cfg` and `~/.config/aacs/KEYDB.cfg` (old file kept as `.bak`). The
  hash, disc count and dates show in Settings, and each change is logged with old and new hashes.
  Both can be turned off in Settings.
- **Playback:** mpv starts once with `--idle --input-ipc-server=<socket>` and stays open between files.
  The socket is in `$XDG_RUNTIME_DIR/rewind/`.
- **Settings:** `~/.config/rewind/settings.json`.
- **Look:** every color is in `src/Rewind.App/Styles/Colors.axaml`. The font is
  [Outfit](https://github.com/Outfitio/Outfit-Fonts) (SIL Open Font License, `Assets/Fonts/OFL.txt`).
