using System.Globalization;
using System.Text.RegularExpressions;
using Rewind.Core.Metadata;

namespace Rewind.Core.Ripping;

/// <summary>A disc whose episodes were numbered earlier, as far as numbering the discs around it needs.</summary>
/// <param name="First">Its first regular (not special) episode, null when it has none.</param>
/// <param name="Last">Its last regular episode.</param>
/// <param name="InDoubt">Its own numbers still wait for an earlier disc (see <see cref="DiscOrder.Doubt"/>).</param>
/// <param name="Count">How many regular episodes it holds; 0 to count them from <paramref name="First"/> to <paramref name="Last"/>.</param>
public sealed record NumberedDisc(string Label, EpisodeSlot? First, EpisodeSlot? Last, bool InDoubt = false, int Count = 0);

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
    /// A disc whose earlier discs haven't been read yet (disc 3 before disc 2) starts that many discs on, at
    /// about as many episodes a disc as the box set's other discs hold, or as this one does: a guess, held
    /// for a look, close enough for the subtitle check to find its episodes.
    /// </summary>
    /// <param name="next">The episode after the last disc numbered, or the one the user typed.</param>
    /// <param name="typed">The user typed <paramref name="next"/> since the last disc: it is where this one starts.</param>
    /// <param name="known">Discs numbered earlier, oldest first; for a disc read twice the newer entry counts.</param>
    /// <param name="lastLabel">The label of the last disc numbered, kept when the list of discs is cleared.</param>
    /// <param name="episodesOnDisc">How many episodes this disc seems to hold, for when no other disc of its set says.</param>
    public static DiscStart StartFor(string label, (int Season, int Episode) next, bool typed,
        IEnumerable<NumberedDisc> known, string? lastLabel, EpisodeGuide? guide, int episodesOnDisc = 0)
    {
        if (SessionProgress.DiscNumberOf(label) is not { } number) return new DiscStart(next.Season, next.Episode);

        var set = new SortedDictionary<int, NumberedDisc>();
        foreach (var disc in known)
            if (InSetOf(label, disc.Label) is { } n) set[n] = disc;

        // Two discs that agree say how many a disc holds. Otherwise the larger of one disc's count and this
        // disc's: a disc with a special or a short last disc of a season counts fewer than the discs around it.
        var perDisc = EpisodesPerDisc(set.Values, guide) is { } c ? c.Agreeing >= 2 ? c.Count : Math.Max(c.Count, episodesOnDisc) : episodesOnDisc;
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
        if (typed) return new DiscStart(next.Season, next.Episode, Doubt: doubt);

        var earlier = set.LastOrDefault(d => d.Key < number && d.Value.Last is not null);
        if (!isLate)
        {
            // Which disc the next episode follows: the last one of this set numbered, if any.
            var from = earlier.Value is not null ? earlier.Key
                : lastLabel is not null && InSetOf(label, lastLabel) is { } l && l < number ? l : 0;
            var missing = number - 1 - from;
            if (missing <= 0 || perDisc <= 0) return new DiscStart(next.Season, next.Episode, Doubt: doubt);
            var start = earlier.Value?.Last is { } end ? After(end, guide) : next;
            var guess = Move(start, missing * perDisc, guide);
            return new DiscStart(guess.Season, guess.Episode, Doubt: Skipped(number, missing, perDisc, start));
        }

        if (earlier.Value?.Last is { } before)
        {
            var after = After(before, guide);
            var missing = number - 1 - earlier.Key;
            if (missing > 0 && perDisc > 0)
            {
                var guess = Move(after, missing * perDisc, guide);
                return new DiscStart(guess.Season, guess.Episode, true, Skipped(number, missing, perDisc, after));
            }
            return new DiscStart(after.Season, after.Episode, true, doubt);
        }
        // Nothing before it: where it started the first time, or before where the discs after it start.
        if (set.TryGetValue(number, out var itself) && itself.First is { } again)
            return new DiscStart(again.Season, again.Episode, true, doubt);
        if (set.FirstOrDefault(d => d.Key > number && d.Value.First is not null) is { Value.First: { } first } later)
        {
            var back = perDisc > 0 ? Move((first.Season, first.Episode), -(later.Key - number) * perDisc, guide) : (first.Season, first.Episode);
            return new DiscStart(back.Season, back.Episode, true, doubt);
        }
        return new DiscStart(next.Season, next.Episode, true, doubt);
    }

    private static string Skipped(int number, int missing, int perDisc, (int Season, int Episode) from) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{DoubtPrefix}disc {number - 1} hasn't been read, so these numbers are a guess: {(missing == 1 ? $"disc {number - 1} holds" : $"discs {number - missing}–{number - 1} hold")} {perDisc} episodes{(missing == 1 ? "" : " each")} from S{from.Season:00}E{from.Episode:00}.");

    private static (int Season, int Episode) After(EpisodeSlot last, EpisodeGuide? guide) =>
        guide?.NextAfter(last) ?? (last.Season, last.End + 1);

    /// <summary>The regular episode <paramref name="by"/> episodes on (or back) in airing order.</summary>
    public static (int Season, int Episode) Move((int Season, int Episode) from, int by, EpisodeGuide? guide)
    {
        var regular = guide?.Slots.Where(s => !s.IsSpecial).ToList();
        var at = regular?.FindIndex(s => s.Season == from.Season && s.Episode == from.Episode) ?? -1;
        if (regular is null || at < 0) return (from.Season, Math.Max(1, from.Episode + by));
        var to = Math.Clamp(at + by, 0, regular.Count - 1);
        // Past the guide's end, numbering goes on in the last season, as Assign does.
        var past = at + by - to;
        return past > 0 ? (regular[to].Season, regular[to].Episode + past) : (regular[to].Season, regular[to].Episode);
    }

    /// <summary>How many regular episodes the set's numbered discs hold, the most common count, and how many discs hold it; null with none.</summary>
    private static (int Count, int Agreeing)? EpisodesPerDisc(IEnumerable<NumberedDisc> discs, EpisodeGuide? guide)
    {
        var regular = guide?.Slots.Where(s => !s.IsSpecial).ToList();
        int? Count(NumberedDisc d)
        {
            if (d is not { First: { } a, Last: { } b }) return null;
            if (d.Count is > 0 and var n) return n;
            var i = regular?.FindIndex(s => s.Season == a.Season && s.Episode == a.Episode) ?? -1;
            var j = regular?.FindIndex(s => s.Season == b.Season && s.Episode == b.End) ?? -1;
            if (i >= 0 && j >= i) return j - i + 1;
            return a.Season == b.Season && b.End >= a.Episode ? b.End - a.Episode + 1 : null;
        }
        var counts = discs.Where(d => !d.InDoubt).Select(Count).OfType<int>().ToList();
        if (counts.Count == 0) return null;
        var most = counts.GroupBy(c => c).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).First();
        return (most.Key, most.Count());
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
