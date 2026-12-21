# MakeMKV in REWIND's packages

The AppImage and the Flatpak bundle ship `makemkvcon` so REWIND rips with no setup.

- **Source:** the official `makemkv-oss` and `makemkv-bin` archives from makemkv.com, checked
  against the SHA-256 sums in `versions.env` (the same archives Flathub's `com.makemkv.MakeMKV` uses).
- **License:** the MakeMKV EULA says "You are allowed to redistribute the Software in its original
  unmodified form" and lets the Linux part be repackaged "as long as program files and this license
  remain unchanged". `makemkvcon` is copied unmodified, and both the EULA and the oss license are
  installed under `share/licenses/makemkv`. The open-source part (`libmakemkv`, `libdriveio`,
  `libmmbd`) is built from `makemkv-oss` without the GUI.
- **Key:** MakeMKV is free while in beta, with a public key that changes about every 60 days.
  REWIND fetches it from the MakeMKV forum at start-up and writes it to `~/.MakeMKV/settings.conf`,
  and never replaces a purchased key.
- **Updating:** bump `MAKEMKV_VERSION` and both checksums here and in the Flatpak manifest, then
  bump REWIND's `<Version>` so a new release is built. An expired MakeMKV version stops working
  until this is done, so the monthly MakeMKV check matters.
