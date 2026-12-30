using System.Globalization;
using System.Text.RegularExpressions;
using Rewind.Core.Metadata;

namespace Rewind.Core.Ripping;

/// <summary>A disc whose episodes were numbered earlier, as far as numbering the discs around it needs.</summary>
/// <param name="First">Its first regular (not special) episode, null when it has none.</param>
/// <param name="Last">Its last regular episode.</param>
/// <param name="InDoubt">Its own numbers still wait for an earlier disc (see <see cref="DiscOrder.Doubt"/>).</param>
public sealed record NumberedDisc(string Label, EpisodeSlot? First, EpisodeSlot? Last, bool InDoubt = false);

/// <summary>Where a disc's episodes start.</summary>
/// <param name="IsLate">Discs after it in the box set, or the disc itself, were numbered before, so it doesn't just carry on from the last disc.</param>
/// <param name="Doubt">Why the start may be wrong, to hold the disc for a look; null when it is certain enough.</param>
public sealed record DiscStart(int Season, int Episode, bool IsLate = false, string? Doubt = null);

/// <summary>
/// The order in which discs are numbered when several drives read at once. Which scan finishes first says
/// nothing about the order of the discs, so a box set goes by the disc numbers in its labels ("…_D1",
/// "…_S2_DISC_3"), and other discs by when they were inserted.
/// </summary>
public static partial class DiscOrder
{
    /// <summary>How every doubt about the order of the discs starts, so it can be taken off once it is settled.</summary>
    public const string DoubtPrefix = "Disc order: ";

    public static bool IsDoubt(string flag) => flag.StartsWith(DoubtPrefix, StringComparison.Ordinal);

    /// <summary>Whether the labels say which of the two discs comes first.</summary>
    public static bool SameSet(string a, string b) =>
        SessionProgress.DiscNumberOf(a) is not null && SessionProgress.DiscNumberOf(b) is not null && SetAcrossSeasons(a) == SetAcrossSeasons(b);

    /// <summary>
    /// Sorts discs into the order to number them: the discs of one box set together, by season and disc
    /// number, at the place of the one inserted first; anything else by when it was inserted.
    /// </summary>
    public static IReadOnlyList<T> Sort<T>(IEnumerable<T> discs, Func<T, string> label, Func<T, int> inserted)
    {
        var all = discs.Select((disc, i) => (disc, i, label: label(disc), at: inserted(disc))).ToList();
        return all
            .GroupBy(d => SessionProgress.DiscNumberOf(d.label) is null
                ? string.Create(CultureInfo.InvariantCulture, $"\n{d.i}")
                : SetAcrossSeasons(d.label), StringComparer.Ordinal)
            .OrderBy(g => g.Min(d => d.at)).ThenBy(g => g.Min(d => d.i))
            .SelectMany(g => g.OrderBy(d => AutoRipPlanner.SeasonInLabel(d.label) ?? 0)
                .ThenBy(d => SessionProgress.DiscNumberOf(d.label) ?? 0).ThenBy(d => d.at).ThenBy(d => d.i))
            .Select(d => d.disc).ToList();
    }

    /// <summary>
    /// Where a disc starts. Usually at the next episode; but a disc that goes in after later discs of its box
    /// set, or again after a failed read, starts after the disc before it, not after the last one numbered.
    /// </summary>
    /// <param name="next">The episode after the last disc numbered, or the one the user typed.</param>
    /// <param name="typed">The user typed <paramref name="next"/> since the last disc: it is where this one starts.</param>
    /// <param name="known">Discs numbered earlier, oldest first; for a disc read twice the newer entry counts.</param>
    /// <param name="lastLabel">The label of the last disc numbered, kept when the list of discs is cleared.</param>
    public static DiscStart StartFor(string label, (int Season, int Episode) next, bool typed,
        IEnumerable<NumberedDisc> known, string? lastLabel, EpisodeGuide? guide)
    {
        if (SessionProgress.DiscNumberOf(label) is not { } number) return new DiscStart(next.Season, next.Episode);

        var set = new SortedDictionary<int, NumberedDisc>();
        foreach (var disc in known)
            if (InSetOf(label, disc.Label) is { } n) set[n] = disc;

        string? doubt = null;
        if (number > 1)
        {
            if (set.TryGetValue(number - 1, out var previous))
            {
                if (previous.InDoubt) doubt = $"{DoubtPrefix}disc {number - 1} before it isn't certain of its numbers yet, so these may be wrong too.";
            }
            else if (lastLabel is null || InSetOf(label, lastLabel) != number - 1)
            {
                doubt = $"{DoubtPrefix}this is disc {number}, but disc {number - 1} hasn't been read. If it still has to go in, these numbers may be its.";
            }
        }

        var isLate = set.Keys.Any(n => n >= number);
        if (typed || !isLate) return new DiscStart(next.Season, next.Episode, Doubt: doubt);

        if (set.LastOrDefault(d => d.Key < number && d.Value.Last is not null).Value?.Last is { } before)
        {
            var after = guide?.NextAfter(before) ?? (before.Season, before.End + 1);
            return new DiscStart(after.Season, after.Episode, true, doubt);
        }
        // Nothing before it: where it started the first time, or where the discs after it were started instead.
        return set.FirstOrDefault(d => d.Key >= number && d.Value.First is not null).Value?.First is { } first
            ? new DiscStart(first.Season, first.Episode, true, doubt)
            : new DiscStart(next.Season, next.Episode, true, doubt);
    }

    /// <summary>The number of <paramref name="other"/> when it is a disc of the same box set (and season) as <paramref name="label"/>.</summary>
    public static int? InSetOf(string label, string other) =>
        string.Equals(SessionProgress.SetOf(label), SessionProgress.SetOf(other), StringComparison.OrdinalIgnoreCase)
            ? SessionProgress.DiscNumberOf(other) : null;

    /// <summary>"S01E07" as an episode, "S01E07-E08" as a title that holds two; null for anything else.</summary>
    public static EpisodeSlot? ParseCode(string code) =>
        CodePattern().Match(code) is { Success: true, Groups: var g }
            ? new EpisodeSlot(int.Parse(g[1].Value, CultureInfo.InvariantCulture), int.Parse(g[2].Value, CultureInfo.InvariantCulture))
                { LastEpisode = g[3].Success ? int.Parse(g[3].Value, CultureInfo.InvariantCulture) : null }
            : null;

    /// <summary>The box set without its season: SHOW_S1_D4 and SHOW_S2_D1 follow each other.</summary>
    private static string SetAcrossSeasons(string label) =>
        SeasonPart().Replace(SessionProgress.SetOf(label).ToUpperInvariant(), "");

    [GeneratedRegex(@"[ _.-]+(?:S|SEASON|SERIES)[ _.-]?\d{1,2}(?![0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonPart();

    [GeneratedRegex(@"^S(\d{1,4})E(\d{1,4})(?:-E(\d{1,4}))?$", RegexOptions.IgnoreCase)]
    private static partial Regex CodePattern();
}
