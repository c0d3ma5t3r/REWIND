namespace Rewind.Core.Settings;

/// <summary>Everything the Settings screen edits. Saved as JSON in ~/.config/rewind/settings.json.</summary>
public sealed class AppSettings
{
    /// <summary>Library root for movies, local or on a mounted NAS share.</summary>
    public string MoviesRoot { get; set; } = Path.Combine(XdgPaths.Videos, "Movies");

    /// <summary>Library root for TV shows.</summary>
    public string ShowsRoot { get; set; } = Path.Combine(XdgPaths.Videos, "Shows");

    /// <summary>
    /// What a rip saves: the lossless MKV, a smaller HEVC copy, or both. Both puts the lossless copy in
    /// <see cref="MoviesLosslessRoot"/> or <see cref="ShowsLosslessRoot"/> under the same name.
    /// </summary>
    public Transcode.RipOutput RipOutput { get; set; } = Transcode.RipOutput.Lossless;

    /// <summary>Where lossless movie copies go when ripping both; empty means "Movies (lossless)" beside <see cref="MoviesRoot"/>.</summary>
    public string MoviesLosslessRoot { get; set; } = string.Empty;

    /// <summary>Where lossless episode copies go when ripping both; empty means "Shows (lossless)" beside <see cref="ShowsRoot"/>.</summary>
    public string ShowsLosslessRoot { get; set; } = string.Empty;

    /// <summary>x265 constant quality (RF) for the smaller copy; lower is better and bigger.</summary>
    public int BlurayQuality { get; set; } = 21;

    /// <summary>RF for DVDs, a little lower than Blu-ray because the source has fewer pixels to spare.</summary>
    public int DvdQuality { get; set; } = 20;

    /// <summary>x265 preset: slower makes smaller files at the same quality.</summary>
    public string EncodePreset { get; set; } = "slow";

    public string EffectiveMoviesLosslessRoot => Blank(MoviesLosslessRoot) ?? Ripping.OutputPlan.DefaultLosslessRoot(MoviesRoot);

    public string EffectiveShowsLosslessRoot => Blank(ShowsLosslessRoot) ?? Ripping.OutputPlan.DefaultLosslessRoot(ShowsRoot);

    public Transcode.EncodeSettings Encode => new(Math.Clamp(BlurayQuality, 0, 51), Math.Clamp(DvdQuality, 0, 51), Blank(EncodePreset) ?? "slow");

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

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

    /// <summary>Show a desktop notification when auto-rip ejects a disc, so you know to insert the next one.</summary>
    public bool NotifyOnEject { get; set; } = true;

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

    /// <summary>
    /// Auto-rip saves a disc straight away when nothing about its names looks off, instead of holding it
    /// on the review list. Off by default: every disc waits for a look.
    /// </summary>
    public bool AutoSaveClearMatches { get; set; }

    /// <summary>
    /// Compare each TV episode's subtitles with known ones before it is saved. Needs an OpenSubtitles API
    /// key (kept in opensubtitles.json); without one nothing is checked.
    /// </summary>
    public bool CheckEpisodeSubtitles { get; set; } = true;

    /// <summary>
    /// Check each file for skips and damaged pictures as it is saved (ffprobe decodes it once, at low
    /// priority). Damaged files are still saved, and marked on the Rip and Library screens.
    /// </summary>
    public bool CheckFilesForDamage { get; set; } = true;

    public Rewind.Core.Ripping.BatchTitles BatchTitles { get; set; } = Rewind.Core.Ripping.BatchTitles.MainFeature;

    /// <summary>Batch mode rips TV discs of one show instead of movies.</summary>
    public bool BatchTv { get; set; }

    public string BatchSeriesTitle { get; set; } = string.Empty;

    public int? BatchSeriesYear { get; set; }

    public string BatchSeriesImdbId { get; set; } = string.Empty;

    /// <summary>Where the next TV disc starts; each queued disc moves it past its last episode.</summary>
    public int BatchSeason { get; set; } = 1;

    public int BatchNextEpisode { get; set; } = 1;

    /// <summary>The label of the last disc numbered, to tell when a disc of the box set is missing in between.</summary>
    public string BatchLastDisc { get; set; } = string.Empty;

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
