using Rewind.Core.Discs;
using Rewind.Core.Naming;

namespace Rewind.Core.Ripping;

/// <summary>Which titles a batch rip saves from each disc.</summary>
public enum BatchTitles
{
    /// <summary>The longest title only.</summary>
    MainFeature,

    /// <summary>The main feature, plus every other title at least the minimum length, as extras.</summary>
    MainFeatureAndExtras,
}

/// <summary>
/// Plans a rip with no questions asked, for discs ripped one after another in batch mode. Each disc is
/// saved as a movie named from its disc name, so it can be renamed later in the media server.
/// </summary>
public static class BatchPlanner
{
    public static RipJob? Plan(string device, DiscInfo disc, string moviesRoot, BatchTitles titles, TimeSpan minLength,
        Transcode.RipOutput output = Transcode.RipOutput.Lossless, string? losslessRoot = null)
    {
        if (disc.MainFeature is not { } main) return null;
        var chosen = titles == BatchTitles.MainFeature
            ? [main]
            : disc.Titles.Where(t => t.Id == main.Id || t.Duration >= minLength).ToList();

        var name = JellyfinNamer.TitleFromLabel(disc.Name ?? disc.VolumeLabel);
        if (string.IsNullOrWhiteSpace(name)) name = disc.DisplayName;

        var plan = RipPlanner.Plan(new RipRequest
        {
            Kind = LibraryKind.Movie,
            Titles = chosen,
            Root = moviesRoot,
            MainTitleId = main.Id,
            Movie = new MovieName(name),
            Output = output,
            LosslessRoot = losslessRoot,
            Source = disc.Type,
        });
        return new RipJob(device, disc.DisplayName, moviesRoot, plan) { Automatic = true };
    }

    /// <summary>
    /// Plans one TV disc: the episodes <see cref="EpisodeDetector"/> finds (each its own title, or one long
    /// title split at chapters), numbered from <paramref name="show"/>'s next episode along TVmaze's airing
    /// order when there is a guide (past specials that don't fit, into the next season), otherwise one after
    /// another. The result says where the next disc carries on. Null when the disc shows no episodes.
    /// </summary>
    public static BatchTvPlan? PlanTv(string device, DiscInfo disc, string showsRoot, BatchShow show,
        Transcode.RipOutput output = Transcode.RipOutput.Lossless, string? losslessRoot = null)
    {
        var guess = EpisodeDetector.Detect(disc.Titles);
        if (guess.Layout == EpisodeLayout.None || guess.Episodes.Count == 0) return null;

        var split = guess.Layout == EpisodeLayout.OneTitle && guess.SuggestedSplit >= 2 ? guess.SuggestedSplit : (int?)null;
        var titles = guess.Layout == EpisodeLayout.OneTitle ? [guess.Episodes[0]] : guess.Episodes.OrderBy(t => t.Id).ToList();
        var lengths = split is { } n
            ? Enumerable.Repeat(titles[0].Duration / n, n).ToList()
            : titles.Select(t => t.Duration).ToList();
        var takenSpecials = (show.TakenSpecials ?? []).Concat(Metadata.SpecialNumbers.InFolders(
            Metadata.SpecialNumbers.FolderOf(showsRoot, show.Series),
            output == Transcode.RipOutput.Both ? Metadata.SpecialNumbers.FolderOf(losslessRoot ?? OutputPlan.DefaultLosslessRoot(showsRoot), show.Series) : null)).ToList();
        var matches = show.Guide?.Assign(show.Season, show.NextEpisode, lengths, takenSpecials)
                      ?? Metadata.EpisodeGuide.Sequential(show.Season, show.NextEpisode, lengths);
        // Specials count up from those already in the library (and on discs on their way), not TVmaze's list.
        matches = Metadata.SpecialNumbers.Renumber(matches, takenSpecials);

        var plan = RipPlanner.Plan(new RipRequest
        {
            Kind = LibraryKind.TvShow,
            Titles = titles,
            Root = showsRoot,
            Series = show.Series,
            Season = show.Season,
            FirstEpisode = show.NextEpisode,
            EpisodeStyle = show.Style,
            SplitInto = split,
            Episodes = matches.Select(m => m.Slot).ToList(),
            Output = output,
            LosslessRoot = losslessRoot,
            Source = disc.Type,
        });

        // The next disc starts after this disc's last regular episode (a special doesn't move the count).
        var last = matches.Select(m => m.Slot).LastOrDefault(s => !s.IsSpecial);
        // With TVmaze's list, the next disc rolls over into the next season (S02E13 → S03E01).
        var (nextSeason, nextEpisode) = last is null ? (show.Season, show.NextEpisode)
            : show.Guide?.NextAfter(last) ?? (last.Season, last.Episode + 1);
        var job = new RipJob(device, disc.DisplayName, showsRoot, plan) { Automatic = true };
        return new BatchTvPlan(job, nextSeason, nextEpisode, matches) { TakenSpecials = takenSpecials };
    }
}

/// <summary>The show a batch of TV discs belongs to, and the episode the next inserted disc starts at.</summary>
/// <param name="TakenSpecials">Season 00 numbers spoken for by discs not saved yet (being saved, or waiting for review).</param>
public sealed record BatchShow(SeriesName Series, int Season, int NextEpisode,
    Metadata.EpisodeGuide? Guide = null, EpisodeFileStyle Style = EpisodeFileStyle.TitleThenCode,
    IReadOnlyList<Metadata.TakenSpecial>? TakenSpecials = null);

/// <summary>A planned TV disc, where the disc after it carries on, and how each title matched TVmaze.</summary>
public sealed record BatchTvPlan(RipJob Job, int NextSeason, int NextEpisode, IReadOnlyList<Metadata.EpisodeMatch> Matches)
{
    /// <summary>Specials already in the library, or on discs on their way there.</summary>
    public IReadOnlyList<Metadata.TakenSpecial> TakenSpecials { get; init; } = [];

    /// <summary>"S01E01–S01E04", or one code for one episode.</summary>
    public string Range
    {
        get
        {
            var first = Matches[0].Slot.Code;
            var last = Matches[^1].Slot.Code;
            return first == last ? first : $"{first}–{last}";
        }
    }

    /// <summary>Episodes whose length doesn't match TVmaze's runtime, to check later.</summary>
    public IEnumerable<Metadata.EpisodeMatch> Mismatches => Matches.Where(m => m.LengthMatches == false);
}
