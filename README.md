# REWIND

**REWIND Extracts, Writes, Indexes, Names & Decodes.** A Linux desktop app for playing and ripping
Blu-rays and DVDs from a USB or internal drive, written in C# with .NET 10 and Avalonia 12.

REWIND wraps existing tools rather than doing its own decryption: `makemkvcon` (robot mode) scans and
rips, `mpv` with libbluray and libmmbd plays. Every tool runs as a child process whose output is parsed
into progress and status. Rips are lossless MKV, named for Jellyfin (Plex reads the same layout).

REWIND is for discs you own.

![Drives screen](docs/screenshots/drives.png)

## Status

| Milestone | State |
| --- | --- |
| 1. Shell and drives: window, navigation, Settings, drive list (USB/internal, disc type) | Done |
| 2. Rip: makemkvcon scan and rip with progress, Jellyfin naming for movies and TV, rip queue | Done |
| 3. Packaging: standalone `.flatpak` bundle and AppImage on GitHub releases | Done |
| Batch ripping: one worker per drive, auto-rip on insert, eject when done, scratch folder | Done |
| 4. Play: Player screen controlling mpv over IPC (discs and files), Library with ffprobe | Done |
| 5. Updates and keys: version checks with changelogs, beta key countdown, KEYDB.cfg download | Planned |
| 6. Transcode, 7. Burn, 8. Embedded video, 9. 4K UHD | Planned |

There is no self-update: REWIND is installed by hand from this repository's releases, and it never
needs a GitHub token.

## Batch ripping

![Batch screen](docs/screenshots/batch.png)

One drive reads one disc at a time, and its read speed is the limit, so the way to back up a pile of
discs faster is more drives. The rip queue keeps one worker per drive: each drive rips its own disc and
all drives run in parallel (Settings › Several drives at once can cap how many). On the **Batch** screen,
batch mode rips every video disc as soon as it is inserted (the main feature, or the extras too, named
from the disc label), opens the tray when the drive is done, and skips discs already in the library.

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
controls it over mpv's JSON IPC socket: pause, seek bar, ±10/30 s, chapter list and previous/next
chapter, audio track, subtitles (or off) and volume, all following what mpv reports, so mpv's own keys
work too. Blu-ray keys come from MakeMKV's libmmbd through libbluray. A drive that is ripping can't be
played until its rip is done.

![Library screen](docs/screenshots/library.png)

The **Library** lists the files in your Movies and Shows folders, recognised from their Jellyfin names
(movies, extras, episodes), with a search box. Selecting a file reads its length, picture, audio and
subtitle languages and chapters with `ffprobe` (from ffmpeg; without it the list still works, without
those details). **Play** opens it in the Player and **Open folder** opens its folder in your file
manager. Half-written rips are never listed.

## Install

There are three ways to get REWIND. The commands are for Ubuntu 24.04 or newer and Debian 13 or newer.
On other distributions, install the packages listed in `packaging/deps/` under their local names.

| | What you get | Includes makemkvcon | Includes mpv |
| --- | --- | --- | --- |
| 1. Download a release | AppImage or Flatpak bundle | Yes | AppImage: yes, Flatpak: no |
| 2. Build a package from a clone | The same AppImage or Flatpak, built on your machine | Yes | AppImage: yes, Flatpak: no |
| 3. Build and run from source | `dotnet run`, for working on the code | Optional, see below | No, uses the system's |

With every option, REWIND keeps the MakeMKV beta key and the English KEYDB.cfg current by itself.

### 1. Download a release

Download from this repository's [Releases](../../releases):

```sh
# AppImage: run it directly
chmod +x REWIND-<version>-x86_64.AppImage
./REWIND-<version>-x86_64.AppImage
./REWIND-<version>-x86_64.AppImage --install     # optional: add it to the app (start) menu

# or the Flatpak bundle: install it, then start REWIND from the app menu
flatpak install --user REWIND-<version>-x86_64.flatpak
flatpak run io.github.c0d3ma5t3r.REWIND
```

To give the AppImage an app-menu entry, use `--install` or Settings › App menu › Add to app menu.
Either one writes `~/.local/share/applications/io.github.c0d3ma5t3r.REWIND.desktop` and an icon that
point at the AppImage where it is now, so move the AppImage to its final place first (for example
`~/Applications`). `--uninstall` or the same button removes the entry. The Flatpak adds its own
menu entry when it's installed.

The Flatpak bundle isn't on Flathub. `flatpak install` fetches only Flathub's Freedesktop runtime.
Inside the sandbox, REWIND runs the host's tools (mpv, udevadm, eject) through `flatpak-spawn --host`.
For Flatpak playback, install mpv on the host: `sudo apt install mpv`. To update, download the newer
release and install it the same way.

### 2. Build a package from a clone

```sh
git clone https://github.com/c0d3ma5t3r/REWIND.git && cd REWIND
./packaging/install-build-deps.sh appimage   # or: flatpak
./packaging/build.sh appimage                # or: flatpak
```

`build.sh` prints the finished file in `out/` and the command to run or install it, the same as
option 1. It runs these steps, and each step can also be run on its own:

| Script | What it does |
| --- | --- |
| `packaging/install-build-deps.sh` | Installs the .NET 10 SDK and the build packages listed in `packaging/deps/` (apt). |
| `packaging/publish.sh` | Builds the app as a self-contained linux-x64 program in `out/publish` (no .NET needed to run it). |
| `packaging/makemkv/build.sh` | Downloads MakeMKV from makemkv.com, checks it against `makemkv/versions.env`, and builds it. See `makemkv/README.md` for the license. |
| `packaging/mpv/build.sh` | Builds mpv 0.42.0, libbluray 1.5.1, libdvdcss and libplacebo from pinned tags (`mpv/versions.env`). |
| `packaging/build-appimage.sh <version>` | Packs out/publish, MakeMKV and mpv into `out/REWIND-<version>-x86_64.AppImage`. Downloads appimagetool once. |
| `packaging/uninstall.sh` | Removes the build packages, build output and installed app again (see below). |
| `packaging/build-flatpak.sh <version>` | Builds `packaging/flatpak/*.yml` with flatpak-builder, which builds MakeMKV inside the Freedesktop SDK, then bundles it into `out/REWIND-<version>-x86_64.flatpak`. |

A first AppImage build takes about 10 minutes, mostly building mpv. Later builds reuse `out/`.

### 3. Build and run from source

```sh
git clone https://github.com/c0d3ma5t3r/REWIND.git && cd REWIND
./packaging/install-build-deps.sh source   # .NET 10 SDK, mpv, udev, eject, and what MakeMKV's build needs
./packaging/build.sh tools                 # optional: builds makemkvcon into ~/.local/bin
dotnet run --project src/Rewind.App
```

Supporting software when running from source:

- **makemkvcon:** `./packaging/build.sh tools` builds the same MakeMKV that the packages ship. It installs
  it under `~/.local/lib/rewind-tools`, with `makemkvcon` in `~/.local/bin`. `./packaging/build.sh tools mpv`
  also builds the pinned mpv 0.42.0 there, which needs the `appimage` build packages. If you already
  have MakeMKV installed, you can skip this step, or set the makemkvcon path in Settings.
- **mpv:** your distribution's mpv works for files and DVDs. Blu-ray playback needs mpv built with
  libbluray, plus libmmbd from MakeMKV.
- **udevadm** (systemd/udev) finds the drives and **eject** opens their trays.

Tests and a run without hardware:

```sh
dotnet test --solution REWIND.slnx
tools/fake-drives/run.sh   # fake USB Blu-ray drive, blank BD-R and makemkvcon. REWIND_FAKE_TWO_DISCS=1: two discs
```

### Uninstall and clean up

`packaging/uninstall.sh` undoes each step. Each part lists what it will remove and asks first
(`--yes` skips the questions):

```sh
./packaging/uninstall.sh deps appimage   # build packages install-build-deps.sh added (or: flatpak, source, all)
./packaging/uninstall.sh build           # out/, bin/, obj/, the Flatpak build cache and the Flatpak SDK
./packaging/uninstall.sh app             # the REWIND Flatpak and build.sh tools' makemkvcon/mpv; --purge: settings too
./packaging/uninstall.sh all             # all three
```

- **`deps`:** finds the packages REWIND's installs added in two places. `install-build-deps.sh` notes
  each package it newly installs in `~/.local/state/rewind/`, and apt's own history
  (`/var/log/apt/history.log*`) records every package an `install-build-deps.sh` run installed,
  dependencies included, so installs made before that note existed are covered too. It only ever
  touches packages on that list, and it keeps, and lists, any of them that something else may need:
  - packages you had before, and packages you (or another installer) later asked apt for by name;
  - anything an installed package outside the list depends on or recommends, and what that needs;
  - system packages (essential, required or important priority, udev, systemd), a package another
    REWIND target still needs, and `flatpak` while any Flatpak app is installed;
  - the .NET SDK, unless you answer yes to its own question (you may use it for other projects).

  Before removing anything it asks apt for a dry run (`apt-get -s remove`); if apt would remove even
  one package beyond the list, it stops and removes nothing. It never runs `apt autoremove`. Add
  `--dry-run` to see what would be removed and kept without changing anything.
- **`build`:** removes the Freedesktop SDK only if a REWIND build installed it. The runtime stays,
  because the REWIND Flatpak runs on it.
- **`app`:** an AppImage is a single file, so just delete it. MakeMKV's files in `~/.MakeMKV` (beta
  key, KEYDB.cfg) are shared with MakeMKV and are kept.

After building a package (option 2), `./packaging/uninstall.sh build` and
`./packaging/uninstall.sh deps appimage` leave only the finished AppImage. Copy it out of `out/` first.

### Every option: drive access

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
- **Troubleshooting:** `./REWIND-<version>-x86_64.AppImage makemkvcon -r info disc:9999` and
  `./REWIND-<version>-x86_64.AppImage mpv --version` run the AppImage's bundled tools directly.

## Releases

`.github/workflows/release.yml` runs on every push to `main`. It builds and tests. When the
`<Version>` in `Directory.Build.props` has no GitHub release yet, it also builds the AppImage and the
Flatpak bundle with the same scripts as option 2, and publishes them as release `v<Version>`. To ship,
bump `<Version>` in the PR. Workflow artifacts are kept for one day. Release files stay until deleted.

## How it works

```
src/Rewind.Core          services, no UI
  Processes/             ProcessRunner: the one place child processes start (cancel, log, line callbacks)
  Drives/                /sys/class/block/sr* + udevadm info; DriveMonitor polls every 2 s and
                         rescans at once on `udevadm monitor` events (polling also works in a sandbox)
  Ripping/MakeMkv/       robot-mode parser (CINFO/TINFO/SINFO, PRGV/PRGT/PRGC, MSG), MakeMkvRipper
  Ripping/               IDiscRipper, RipPlanner (titles -> Jellyfin paths), RipQueue
  Naming/                JellyfinNamer: movies, editions, IMDb ids, extras, episodes, Season 00
  Playback/              MpvIpcClient (JSON IPC over a Unix socket), MpvPlayer (start, observe, control)
  Library/               LibraryScanner (Jellyfin layout), MediaProbe (ffprobe JSON)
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
  `Shows/Series (2018)/Season 01/Series S01E01.mkv`, numbered in disc order from the first episode.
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
  The socket is in `$XDG_RUNTIME_DIR/rewind/`, or in the Flatpak in `$XDG_RUNTIME_DIR/app/<app id>/`,
  which the sandbox shares with the host, where mpv runs.
- **Settings:** `~/.config/rewind/settings.json`.
