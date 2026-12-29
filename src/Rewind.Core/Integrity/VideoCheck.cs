using System.Globalization;

namespace Rewind.Core.Integrity;

/// <summary>The kinds of damage a check can find.</summary>
public enum ProblemKind
{
    /// <summary>The picture or sound jumps ahead: part of the video is missing, so players skip.</summary>
    Skip,

    /// <summary>The timestamps go backwards, which makes players stutter or jump back.</summary>
    Backwards,

    /// <summary>Pictures or sound that can't be decoded, seen as blocks, smears or clicks.</summary>
    Damaged,

    /// <summary>The file is noticeably shorter than the disc's title or the file it was made from.</summary>
    Shorter,

    /// <summary>makemkvcon reported sectors it could not read from the disc.</summary>
    ReadErrors,

    /// <summary>ffprobe could not read the file at all.</summary>
    Unreadable,
}

/// <param name="At">Where in the video, when known.</param>
/// <param name="Missing">How much is missing at that point, for a skip.</param>
public sealed record VideoProblem(ProblemKind Kind, string Text, TimeSpan? At = null, TimeSpan? Missing = null);

/// <summary>What a check of one file found. No problems means it plays through without jumps.</summary>
public sealed record VideoCheck(string Path, TimeSpan Duration, IReadOnlyList<VideoProblem> Problems, DateTimeOffset CheckedAt)
{
    public bool IsClean => Problems.Count == 0;

    /// <summary>"Skips at 12:31 (5 s missing) · 14 damaged pictures", or "No problems found".</summary>
    public string Summary => IsClean ? "No problems found" : string.Join(" · ", Problems.Select(p => p.Text));

    /// <summary>True when the damage came from the disc, so reading it again (after cleaning) may give a clean file.</summary>
    public bool FromDisc => Problems.Any(p => p.Kind == ProblemKind.ReadErrors);

    /// <summary>The same check, with another problem added.</summary>
    public VideoCheck With(VideoProblem problem) => this with { Problems = [.. Problems, problem] };

    internal static string Time(TimeSpan t) =>
        t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);
}
