# HandBrakeCLI

`build.sh` builds HandBrakeCLI from the release source pinned in `versions.env`, for the smaller (HEVC)
copies REWIND makes when a rip is set to "Smaller copy" or "Both". The AppImage puts it in
`usr/lib/handbrake` with the libraries it needs, behind a wrapper on PATH.

To bump: change `HANDBRAKE_VERSION` and `HANDBRAKE_SHA256` (from the release's `.sha256` file on
github.com/HandBrake/HandBrake/releases) here and in `src/Rewind.Core/Updates/PinnedVersions.cs`.

HandBrake is GPL-2.0; its licence is copied into the AppImage beside it.
