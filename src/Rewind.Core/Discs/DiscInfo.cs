namespace Rewind.Core.Discs;

public enum DiscType
{
    Unknown,
    BluRay,
    Dvd,
}

public enum TrackType
{
    Unknown,
    Video,
    Audio,
    Subtitle,
}

/// <summary>MakeMKV's stream flags (AP_AVStreamFlag_* in apdefs.h).</summary>
[Flags]
public enum TrackFlags
{
    None = 0,
    DirectorsComments = 1,
    AlternateDirectorsComments = 2,
    ForVisuallyImpaired = 4,
    CoreAudio = 256,
    SecondaryAudio = 512,
    HasCoreAudio = 1024,
    DerivedStream = 2048,
    ForcedSubtitles = 4096,
    ProfileSecondaryStream = 16384,
}

public sealed record TrackInfo(
    int Index,
    TrackType Type,
    string? LanguageCode,
    string? LanguageName,
    string? Codec,
    string? Description,
    string? ChannelLayout,
    string? VideoSize,
    TrackFlags Flags)
{
    public bool IsCommentary => (Flags & (TrackFlags.DirectorsComments | TrackFlags.AlternateDirectorsComments)) != 0;

    public string Label
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(LanguageName)) parts.Add(LanguageName);
            if (!string.IsNullOrEmpty(Codec)) parts.Add(Codec);
            if (Type == TrackType.Audio && !string.IsNullOrEmpty(ChannelLayout)) parts.Add(ChannelLayout);
            if (Type == TrackType.Video && !string.IsNullOrEmpty(VideoSize)) parts.Add(VideoSize);
            var text = parts.Count > 0 ? string.Join(' ', parts) : $"Track {Index}";
            if (IsCommentary) text += " (commentary)";
            if ((Flags & TrackFlags.ForcedSubtitles) != 0) text += " (forced)";
            return text;
        }
    }
}

public sealed record TitleInfo(
    int Id,
    string? Name,
    TimeSpan Duration,
    long SizeBytes,
    int Chapters,
    string? SourceFileName,
    string? OutputFileName,
    IReadOnlyList<TrackInfo> Tracks)
{
    public IEnumerable<TrackInfo> Audio => Tracks.Where(t => t.Type == TrackType.Audio);
    public IEnumerable<TrackInfo> Subtitles => Tracks.Where(t => t.Type == TrackType.Subtitle);
}

public sealed record DiscInfo(DiscType Type, string? Name, string? VolumeLabel, IReadOnlyList<TitleInfo> Titles)
{
    /// <summary>The main feature guess: the longest title, larger size breaking a tie.</summary>
    public TitleInfo? MainFeature => Titles
        .OrderByDescending(t => t.Duration)
        .ThenByDescending(t => t.SizeBytes)
        .FirstOrDefault();

    /// <summary>A name to show and to start the movie title from.</summary>
    public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name! : VolumeLabel ?? "Disc";
}
