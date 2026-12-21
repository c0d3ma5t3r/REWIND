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
| 4. Play: mpv over IPC for discs and files, Library with ffprobe | Planned (Play main feature already opens mpv's own window) |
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

## Install

Download from this repository's [Releases](../../releases). Both packages include MakeMKV's
`makemkvcon` (see `packaging/makemkv/README.md` for the license), and REWIND keeps the MakeMKV beta key
and KEYDB.cfg current by itself, so ripping needs no setup. The AppImage also includes mpv 0.42.0
(with libbluray 1.5.1, libdvdcss and libplacebo, built from source by `packaging/mpv/build.sh`) for
playback; the Flatpak still uses the system's mpv. Drive detection uses the system's udev and eject.

MakeMKV reaches drives through the Linux SCSI generic driver, so the `sg` kernel module must be
loaded (`ls /dev/sg*` lists a node per drive). If it is not, REWIND shows the fix:
`sudo modprobe sg`, and `echo sg | sudo tee /etc/modules-load.d/sg.conf` to load it at every start.

- **AppImage:** `chmod +x REWIND-<version>-x86_64.AppImage` and run it. For troubleshooting,
  `./REWIND-<version>-x86_64.AppImage makemkvcon -r info disc:9999` and
  `./REWIND-<version>-x86_64.AppImage mpv --version` run the bundled tools.
- **Flatpak bundle:** `flatpak install --user REWIND-<version>-x86_64.flatpak`, then
  `flatpak run io.github.c0d3ma5t3r.REWIND` or start REWIND from the app menu. The bundle is
  standalone: it is not on Flathub and needs no remote except Flathub's Freedesktop runtime, which
  `flatpak install` fetches. Inside the sandbox REWIND runs the host's tools through
  `flatpak-spawn --host`, and it has access to the whole filesystem and to `/dev/sr*`, so it behaves
  like the AppImage.

To update, download the newer release and install it the same way.

## Releases

`.github/workflows/release.yml` runs on every push to `main`: it builds and tests, and when the
`<Version>` in `Directory.Build.props` has no GitHub release yet, it builds the AppImage and the
Flatpak bundle and publishes them as release `v<Version>` with generated notes. So to ship, bump
`<Version>` in the PR. Workflow artifacts are kept for one day; release files stay until deleted.

Locally:

```sh
./packaging/publish.sh                   # self-contained linux-x64 build in out/publish
./packaging/build-appimage.sh 0.1.0      # out/REWIND-0.1.0-x86_64.AppImage
./packaging/build-flatpak.sh 0.1.0       # out/REWIND-0.1.0-x86_64.flatpak (needs flatpak-builder)
```

## Requirements

- .NET 10 SDK to build (`sudo apt install dotnet-sdk-10.0` on Ubuntu 24.04).
- From source only: [MakeMKV](https://www.makemkv.com/forum/viewforum.php?f=3) for `makemkvcon`
  (the AppImage and Flatpak ship it).
- From source and in the Flatpak: `mpv` built with libbluray (pinned 0.42.0 / libbluray 1.5.1), plus
  libmmbd (from MakeMKV) for Blu-ray and libdvdcss for DVD playback (the AppImage ships all of these).
- The `sg` kernel module (MakeMKV needs `/dev/sg*`).
- `udevadm` (systemd/udev) for drive and disc detection, and `eject`.
- Membership of the `cdrom` group (Debian, Ubuntu) or `optical` (Arch). REWIND shows a banner with
  the fix if it cannot open a drive.

## Build and run

```sh
dotnet build REWIND.slnx
dotnet test --solution REWIND.slnx
dotnet run --project src/Rewind.App
```

No drive at hand? `tools/fake-drives/run.sh` starts REWIND with a fake USB Blu-ray drive, a fake
internal drive with a blank BD-R, and a fake `makemkvcon` that replays a captured scan and pretends
to rip.

## How it works

```
src/Rewind.Core          services, no UI
  Processes/             ProcessRunner: the one place child processes start (cancel, log, line callbacks)
  Drives/                /sys/class/block/sr* + udevadm info; DriveMonitor polls every 2 s and
                         rescans at once on `udevadm monitor` events (polling also works in a sandbox)
  Ripping/MakeMkv/       robot-mode parser (CINFO/TINFO/SINFO, PRGV/PRGT/PRGC, MSG), MakeMkvRipper
  Ripping/               IDiscRipper, RipPlanner (titles -> Jellyfin paths), RipQueue
  Naming/                JellyfinNamer: movies, editions, IMDb ids, extras, episodes, Season 00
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
- **Settings:** `~/.config/rewind/settings.json`.
