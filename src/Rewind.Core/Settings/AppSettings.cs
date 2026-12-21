namespace Rewind.Core.Settings;

/// <summary>Everything the Settings screen edits. Saved as JSON in ~/.config/rewind/settings.json.</summary>
public sealed class AppSettings
{
    /// <summary>Library root for movies, local or on a mounted NAS share.</summary>
    public string MoviesRoot { get; set; } = Path.Combine(XdgPaths.Videos, "Movies");

    /// <summary>Library root for TV shows.</summary>
    public string ShowsRoot { get; set; } = Path.Combine(XdgPaths.Videos, "Shows");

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

    public string EffectiveMakeMkvCon => string.IsNullOrWhiteSpace(MakeMkvConPath) ? "makemkvcon" : MakeMkvConPath;

    public string EffectiveMpv => string.IsNullOrWhiteSpace(MpvPath) ? "mpv" : MpvPath;
}
