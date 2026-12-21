using Rewind.Core.Drives;
using Rewind.Core.Processes;

namespace Rewind.Core.Tools;

/// <summary>
/// Opens a disc in mpv's own window. This is the stop-gap until the Player milestone, which drives
/// mpv over its JSON IPC socket. Blu-ray keys come from libmmbd (MakeMKV's library) through libbluray.
/// </summary>
public static class MpvLauncher
{
    /// <summary>
    /// Plays the disc's longest title. mpv numbers titles its own way (libbluray/libdvdnav), not as
    /// MakeMKV does, so the main feature is asked for as "longest" rather than by MakeMKV's title id.
    /// For DVD, mpv's dvd:// with no title also starts the longest one.
    /// </summary>
    public static ProcessSpec ForMainFeature(string mpv, OpticalDrive drive)
    {
        if (drive.Media.Kind == MediaKind.Dvd)
            return new ProcessSpec(mpv, "dvd://", $"--dvd-device={drive.Device}");

        return new ProcessSpec(mpv, "bd://longest", $"--bluray-device={drive.Device}")
        {
            Environment = new Dictionary<string, string>
            {
                ["LIBAACS_PATH"] = "libmmbd",
                ["LIBBDPLUS_PATH"] = "libmmbd",
            },
        };
    }
}
