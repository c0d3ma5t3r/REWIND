namespace Rewind.Core.Settings;

/// <summary>Everything the Settings screen edits. Saved as JSON in ~/.config/rewind/settings.json.</summary>
public sealed class AppSettings
{
    /// <summary>Library root for movies, local or on a mounted NAS share.</summary>
    public string MoviesRoot { get; set; } = Path.Combine(XdgPaths.Videos, "Movies");

    /// <summary>Library root for TV shows.</summary>
    public string ShowsRoot { get; set; } = Path.Combine(XdgPaths.Videos, "Shows");

    /// <summary>
    /// How episode files are named. TitleThenCode: "RoseS01E01.mkv". SeriesCodeTitle, Jellyfin's
    /// documented style: "Doctor Who S01E01 Rose.mkv". Both are found by Jellyfin.
    /// </summary>
    public Naming.EpisodeFileStyle EpisodeStyle { get; set; } = Naming.EpisodeFileStyle.TitleThenCode;

    /// <summary>
    /// Draw the window with the graphics card (OpenGL) instead of the CPU. Off by default: with some
    /// drivers (NVIDIA on X11 seen) the window's OpenGL surface is lost while the screen is locked and
    /// the window stays blank. The CPU draws REWIND's screens easily; video plays in mpv either way.
    /// Takes effect at the next start.
    /// </summary>
    public bool GpuRendering { get; set; }

    /// <summary>Titles shorter than this are hidden on the Drives and Rip screens.</summary>
    public int MinTitleMinutes { get; set; } = 10;

    /// <summary>
    /// The --minlength makemkvcon gets, in seconds. Lower than <see cref="MinTitleMinutes"/> so short
    /// extras can still be shown on request.
    /// </summary>
    public int MakeMkvMinLengthSeconds { get; set; } = 120;

    /// <summary>ISO 639-2 codes, most wanted first, for audio and subtitle tracks.</summary>
    public List<string> PreferredLanguages { get; set; } = ["eng"];

    public bool IncludeCommentary { get; set; }

    /// <summary>Tool overrides; empty means "find it on PATH".</summary>
    public string MakeMkvConPath { get; set; } = string.Empty;

    public string MpvPath { get; set; } = string.Empty;

    /// <summary>Fetch MakeMKV's public beta key from the MakeMKV forum and keep settings.conf current.</summary>
    public bool AutoUpdateBetaKey { get; set; } = true;

    /// <summary>Check the English KEYDB.cfg on the FindVUK Online Database daily and install changes.</summary>
    public bool AutoUpdateKeyDb { get; set; } = true;

    public DateTime? LastKeyDbCheckUtc { get; set; }

    /// <summary>SHA-256 of the KEYDB.cfg REWIND installed last, and when it changed.</summary>
    public string? KeyDbSha256 { get; set; }

    public DateTime? KeyDbChangedUtc { get; set; }

    public DateTime? LastBetaKeyCheckUtc { get; set; }

    /// <summary>The forum post's "valid until" text for the installed beta key, such as "end of February 2027".</summary>
    public string? BetaKeyValidUntil { get; set; }

    /// <summary>Check once a day whether MakeMKV, mpv, libbluray, HandBrake or Avalonia have newer releases.</summary>
    public bool AutoCheckDependencyUpdates { get; set; } = true;

    /// <summary>Batch mode: rip each video disc as soon as it is inserted and scanned.</summary>
    public bool BatchRipOnInsert { get; set; }

    public Rewind.Core.Ripping.BatchTitles BatchTitles { get; set; } = Rewind.Core.Ripping.BatchTitles.MainFeature;

    /// <summary>Open the tray when a drive has finished reading a disc, ready for the next one.</summary>
    public bool EjectWhenDone { get; set; } = true;

    /// <summary>Most discs read at once; 0 means one per drive.</summary>
    public int MaxParallelRips { get; set; }

    /// <summary>
    /// Optional fast local folder (an SSD) that rips are written to first, then copied to the library in
    /// the background. Empty: write straight to the library.
    /// </summary>
    public string ScratchFolder { get; set; } = string.Empty;

    /// <summary>Pass --noscan to makemkvcon, so parallel rips leave each other's drives alone.</summary>
    public bool MakeMkvNoScan { get; set; } = true;

    /// <summary>makemkvcon --cache size in MB; 0 keeps MakeMKV's own setting.</summary>
    public int MakeMkvCacheMegabytes { get; set; }

    public string EffectiveMakeMkvCon => string.IsNullOrWhiteSpace(MakeMkvConPath) ? "makemkvcon" : MakeMkvConPath;

    public string EffectiveMpv => string.IsNullOrWhiteSpace(MpvPath) ? "mpv" : MpvPath;
}
