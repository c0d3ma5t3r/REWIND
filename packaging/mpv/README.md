# mpv in REWIND's AppImage

The AppImage ships mpv so "Play" works with no setup. `build.sh` builds it from the tags pinned in
`versions.env`, and checks each tag against its commit:

- **mpv** 0.42.0 (GPL-2.0-or-later), from github.com/mpv-player/mpv.
- **libbluray** 1.5.1 (LGPL-2.1), from code.videolan.org/videolan/libbluray. BD-J menus are off.
- **libdvdcss** 1.5.0 (GPL-2.0-or-later), from code.videolan.org/videolan/libdvdcss, so DVDs play.
- **libplacebo** 7.387.0 (LGPL-2.1), from github.com/haasn/libplacebo (mpv 0.42 needs ≥ 7.387).

FFmpeg, libass and the other libraries come from Ubuntu 24.04 and are copied in by
`appimage/bundle-libs.sh`, which leaves out the graphics, audio and font stacks the host must provide.
For Blu-ray, libbluray loads MakeMKV's `libmmbd` (copied next to mpv) as its AACS and BD+ library;
REWIND sets `LIBAACS_PATH` and `LIBBDPLUS_PATH` when it starts mpv. The licenses are in
`usr/lib/mpv/licenses` inside the AppImage, and the sources are at the tags above.

To update mpv or a library, change its version and commit in `versions.env` together.
