using Rewind.Core.Discs;

namespace Rewind.Core.Ripping;

public enum EpisodeLayout
{
    /// <summary>Nothing on the disc looks like episodes.</summary>
    None,

    /// <summary>Each episode is its own title, as on most TV DVDs.</summary>
    SeparateTitles,

    /// <summary>All episodes are in one long title, one after the other, with chapter marks.</summary>
    OneTitle,
}

/// <summary>What <see cref="EpisodeDetector"/> found.</summary>
public sealed record EpisodeGuess(
    EpisodeLayout Layout,
    IReadOnlyList<TitleInfo> Episodes,
    IReadOnlyList<TitleInfo> PlayAll,
    int SuggestedSplit)
{
    public static readonly EpisodeGuess Nothing = new(EpisodeLayout.None, [], [], 0);

    /// <summary>The titles among <see cref="Episodes"/> that are twice as long as the others: a two-parter in one title.</summary>
    public IReadOnlyList<TitleInfo> Doubles { get; init; } = [];

    /// <summary>Titles too short to be sure they aren't episodes, or too long for one, that nothing explains. They are not in <see cref="Episodes"/>.</summary>
    public IReadOnlyList<TitleInfo> Unsure { get; init; } = [];

    /// <summary>A title kept as a two-parter that may instead play the disc's two episodes in one.</summary>
    public TitleInfo? MaybePlayAll { get; init; }
}

/// <summary>
/// Finds the episodes on a TV disc. Most DVDs keep each episode in its own title, plus a "play all"
/// title that strings them together; some have only the long title. Episodes are the group of titles of
/// similar length that fills most of the disc, near the show's usual length when that is known; shorter
/// titles are extras. A title as long as all the episodes together is "play all" and is left out. A
/// two-parter or a feature-length episode is much longer than the rest: twice as long is taken for a
/// two-parter, and anything else is kept when "play all" is exactly as long as the episodes with it.
/// A disc whose only long title has many chapters is offered for splitting at chapters.
/// </summary>
public static class EpisodeDetector
{
    /// <summary>Shorter titles are menus, logos and trailers, not episodes.</summary>
    public static readonly TimeSpan MinimumEpisode = TimeSpan.FromMinutes(8);

    /// <summary>Titles from this share of the usual length are episodes; shorter ones are extras unless "play all" has them.</summary>
    private const double Shortest = 0.75;
    private const double ShortestProven = 0.6;
    private const double Longest = 1.6;

    /// <param name="titles">Every title on the disc.</param>
    /// <param name="runtime">How long the show's episodes usually are (<see cref="Metadata.EpisodeGuide.UsualRuntime"/>), when known.</param>
    public static EpisodeGuess Detect(IReadOnlyList<TitleInfo> titles, TimeSpan? runtime = null)
    {
        var long_ = titles.Where(t => t.Duration >= MinimumEpisode).OrderBy(t => t.Id).ToList();
        if (long_.Count == 0) return EpisodeGuess.Nothing;

        // The same episode is often reachable through two titles; keep the first of exact duplicates.
        var distinct = new List<TitleInfo>();
        foreach (var t in long_)
            if (!distinct.Any(d => Math.Abs((d.Duration - t.Duration).TotalSeconds) < 1 && d.SizeBytes == t.SizeBytes))
                distinct.Add(t);

        var group = UsualLength(distinct, runtime, out var fitsRuntime);
        var usual = Median(group.Select(Seconds));
        var episodes = distinct.Where(t => Seconds(t) >= usual * Shortest && Seconds(t) <= usual * Longest).ToList();
        if (episodes.Count >= 2 || fitsRuntime) return Separate(distinct, episodes, usual);

        // One long title holding everything: split it at chapters.
        var only = distinct.MaxBy(t => t.Duration)!;
        if (only.Chapters >= 4 && only.Duration >= TimeSpan.FromMinutes(40))
            return new EpisodeGuess(EpisodeLayout.OneTitle, [only], [], SuggestSplit(only));
        return EpisodeGuess.Nothing;
    }

    private static EpisodeGuess Separate(IReadOnlyList<TitleInfo> distinct, IReadOnlyList<TitleInfo> episodes, double usual)
    {
        var longer = distinct.Where(t => Seconds(t) > usual * Longest).ToList();
        var shorter = distinct.Where(t => Seconds(t) >= usual * ShortestProven && Seconds(t) < usual * Shortest).ToList();
        var isDouble = (TitleInfo t) => Seconds(t) >= usual * 1.85 && Seconds(t) <= usual * 2.15;

        var (playAll, proven) = FindPlayAll(episodes, longer, shorter);
        var all = playAll is null ? [] : longer.Where(t => !proven.Contains(t) && Math.Abs(Seconds(t) - Seconds(playAll)) <= Seconds(playAll) * 0.03).ToList();

        TitleInfo? maybe = null;
        if (all.Count == 0 && episodes.Count >= 2)
        {
            // Not to the second, as when "play all" leaves out a recap or adds an extra.
            var sum = episodes.Sum(Seconds);
            var near = longer.Where(t => Math.Abs(Seconds(t) - sum) <= sum * 0.03
                                         || Math.Abs(Seconds(t) - sum - longer.Where(isDouble).Where(d => d != t).Sum(Seconds)) <= sum * 0.03).ToList();
            // Two episodes together are as long as a two-parter. Dropping an episode is worse than reading one title too many.
            if (episodes.Count == 2 && near.Count == 1 && isDouble(near[0])) maybe = near[0];
            else all = near;
        }

        var doubles = longer.Where(t => isDouble(t) && !all.Contains(t)).ToList();
        var found = episodes.Concat(proven).Concat(doubles).Distinct().OrderBy(t => t.Id).ToList();
        // With "play all" to the second, what it leaves out is no episode.
        var unsure = playAll is not null ? [] : longer.Concat(shorter).Except(found).Except(all).OrderBy(t => t.Id).ToList();
        return new EpisodeGuess(EpisodeLayout.SeparateTitles, found, all, 0) { Doubles = doubles, Unsure = unsure, MaybePlayAll = maybe };
    }

    private static double Seconds(TitleInfo t) => t.Duration.TotalSeconds;

    /// <summary>
    /// The titles that show how long this disc's episodes are: the group of similar length that is longest in
    /// total, so a handful of extras doesn't outweigh two episodes. Titles that fit the show's usual length go first.
    /// </summary>
    private static IReadOnlyList<TitleInfo> UsualLength(IReadOnlyList<TitleInfo> titles, TimeSpan? runtime, out bool fitsRuntime)
    {
        fitsRuntime = false;
        if (runtime is { } r)
        {
            // TVmaze gives the broadcast slot: 60 minutes for a 42-minute episode.
            var fitting = titles.Where(t => t.Duration >= r * 0.6 && t.Duration <= r * 1.2).ToList();
            if (fitting.Count > 0)
            {
                fitsRuntime = true;
                return Heaviest(fitting);
            }
        }
        return Heaviest(titles);

        static IReadOnlyList<TitleInfo> Heaviest(IReadOnlyList<TitleInfo> titles)
        {
            var groups = titles.Select(t => titles.Where(o => o.Duration >= t.Duration && o.Duration <= t.Duration * 1.35).ToList())
                .OrderByDescending(g => g.Sum(Seconds)).ThenBy(g => g[0].Id).ToList();
            var single = groups[0];
            // One "play all", or two versions of it, weighs as much as the episodes in it.
            var several = groups.Where(g => g.Count > single.Count && g.Count >= 2 && g.Average(Seconds) < single.Average(Seconds)
                                            && g.Sum(Seconds) >= single.Max(Seconds) * (g.Count >= 3 ? 0.5 : 0.8)).ToList();
            return single.Count <= 2 && several.Count > 0 ? several[0] : single;
        }
    }

    /// <summary>
    /// The "play all" title that is as long as the episodes together, to within a second a title, and the titles
    /// of unusual length that it shows are episodes too. Doctor Who series 8 opens with a 1:16:43 episode among
    /// 47-minute ones. Null when nothing adds up.
    /// </summary>
    private static (TitleInfo? PlayAll, IReadOnlyList<TitleInfo> Proven) FindPlayAll(IReadOnlyList<TitleInfo> episodes, IReadOnlyList<TitleInfo> longer, IReadOnlyList<TitleInfo> shorter)
    {
        var usual = episodes.Sum(Seconds);
        foreach (var playAll in longer.OrderByDescending(t => t.Duration))
        {
            var candidates = longer.Where(t => t.Duration < playAll.Duration).Take(6).Concat(shorter.Take(4)).ToList();
            // Every combination of the few candidates, those with the fewest first.
            foreach (var mask in Enumerable.Range(0, 1 << candidates.Count).OrderBy(m => int.PopCount(m)))
            {
                var chosen = candidates.Where((_, i) => (mask & (1 << i)) != 0).ToList();
                if (episodes.Count + chosen.Count < 2) continue;
                if (Math.Abs(usual + chosen.Sum(Seconds) - Seconds(playAll)) <= episodes.Count + chosen.Count) return (playAll, chosen);
            }
        }
        return (null, []);
    }

    /// <summary>
    /// A first guess at how many episodes one long title holds: common TV lengths are about 22 or 44
    /// minutes, so whichever divides the length more evenly. The user corrects it on the Rip screen.
    /// </summary>
    public static int SuggestSplit(TitleInfo title)
    {
        var minutes = title.Duration.TotalMinutes;
        int Best(double length) => Math.Max(2, (int)Math.Round(minutes / length));
        double Error(double length) => Math.Abs(minutes / Best(length) - length) / length;
        var hour = Best(44);
        var half = Best(22);
        var guess = Error(44) <= Error(22) ? hour : half;
        return Math.Min(guess, Math.Max(2, title.Chapters));
    }

    private static double Median(IEnumerable<double> values)
    {
        var v = values.OrderBy(x => x).ToList();
        return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }
}
