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
}

/// <summary>
/// Finds the episodes on a TV disc. Most DVDs keep each episode in its own title, plus a "play all"
/// title that strings them together; some have only the long title. Episodes are the titles of
/// similar length, in disc order; a title as long as several others together is "play all" and is
/// left out. A feature-length episode is much longer than the rest, so it is kept when "play all" is
/// exactly as long as the episodes with it. A disc whose only long title has many chapters is offered for splitting at chapters.
/// </summary>
public static class EpisodeDetector
{
    /// <summary>Shorter titles are menus, logos and trailers, not episodes.</summary>
    public static readonly TimeSpan MinimumEpisode = TimeSpan.FromMinutes(8);

    public static EpisodeGuess Detect(IReadOnlyList<TitleInfo> titles)
    {
        var long_ = titles.Where(t => t.Duration >= MinimumEpisode).OrderBy(t => t.Id).ToList();
        if (long_.Count == 0) return EpisodeGuess.Nothing;

        // The same episode is often reachable through two titles; keep the first of exact duplicates.
        var distinct = new List<TitleInfo>();
        foreach (var t in long_)
            if (!distinct.Any(d => Math.Abs((d.Duration - t.Duration).TotalSeconds) < 1 && d.SizeBytes == t.SizeBytes))
                distinct.Add(t);

        var playAll = distinct.Where(t => IsPlayAll(t, distinct)).ToList();
        var rest = distinct.Except(playAll).ToList();

        if (rest.Count >= 2)
        {
            var median = Median(rest.Select(t => t.Duration.TotalSeconds));
            var episodes = rest.Where(t => t.Duration.TotalSeconds >= median * 0.6 && t.Duration.TotalSeconds <= median * 1.6).ToList();
            if (episodes.Count >= 2)
            {
                var longer = distinct.Where(t => t.Duration.TotalSeconds > median * 1.6).ToList();
                var featureLength = FeatureLengthEpisodes(episodes, longer);
                return new EpisodeGuess(EpisodeLayout.SeparateTitles,
                    episodes.Concat(featureLength).OrderBy(t => t.Id).ToList(), playAll.Except(featureLength).ToList(), 0);
            }
        }

        // One long title holding everything: split it at chapters.
        var only = (playAll.Count > 0 ? playAll : rest).OrderByDescending(t => t.Duration).FirstOrDefault();
        if (only is { Chapters: >= 4 } && only.Duration >= TimeSpan.FromMinutes(40))
            return new EpisodeGuess(EpisodeLayout.OneTitle, [only], [], SuggestSplit(only));

        return EpisodeGuess.Nothing;
    }

    /// <summary>
    /// The titles too long to pass as episodes that "play all" shows are episodes: its length is that of the
    /// usual episodes and these together, to within a second a title. Doctor Who series 8 opens with a 1:16:43
    /// episode among 47-minute ones. Empty when the usual episodes already fill "play all", or nothing adds up.
    /// </summary>
    private static IReadOnlyList<TitleInfo> FeatureLengthEpisodes(IReadOnlyList<TitleInfo> episodes, IReadOnlyList<TitleInfo> longer)
    {
        if (longer.Count < 2) return [];
        var playAll = longer.MaxBy(t => t.Duration)!;
        var candidates = longer.Where(t => t != playAll).Take(8).ToList();
        var usual = episodes.Sum(t => t.Duration.TotalSeconds);
        // Every combination of the few candidates, starting with none of them.
        for (var mask = 0; mask < 1 << candidates.Count; mask++)
        {
            var chosen = candidates.Where((_, i) => (mask & (1 << i)) != 0).ToList();
            var sum = usual + chosen.Sum(t => t.Duration.TotalSeconds);
            if (Math.Abs(sum - playAll.Duration.TotalSeconds) <= episodes.Count + chosen.Count) return chosen;
        }
        return [];
    }

    /// <summary>True when the title is as long as two or more of the other titles together (±3%).</summary>
    private static bool IsPlayAll(TitleInfo t, IReadOnlyList<TitleInfo> all)
    {
        var others = all.Where(o => o != t && o.Duration < t.Duration).Select(o => o.Duration.TotalSeconds).ToList();
        if (others.Count < 2) return false;
        var total = t.Duration.TotalSeconds;
        // Sum of all the shorter titles, or of all but the extra ones: try every count from all of them down to two.
        var sorted = others.OrderBy(x => x).ToList();
        for (var take = sorted.Count; take >= 2; take--)
        {
            for (var skip = 0; skip + take <= sorted.Count; skip++)
            {
                var sum = sorted.Skip(skip).Take(take).Sum();
                if (Math.Abs(sum - total) <= total * 0.03) return true;
            }
        }
        return false;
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
