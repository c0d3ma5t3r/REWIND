using Rewind.Core.Discs;
using Rewind.Core.Naming;

namespace Rewind.Core.Ripping;

public enum LibraryKind
{
    Movie,
    TvShow,
}

/// <summary>
/// One title to save, and where its finished file goes. With <see cref="SplitTargets"/>, the title holds
/// several episodes: it is ripped once, then split at chapters into one file per target, in order.
/// </summary>
public sealed record PlannedTitle(TitleInfo Title, string TargetPath)
{
    public IReadOnlyList<string>? SplitTargets { get; init; }

    /// <summary>Every file this title becomes.</summary>
    public IReadOnlyList<string> AllTargets => SplitTargets ?? [TargetPath];
}

/// <summary>What the user filled in on the Rip screen.</summary>
public sealed record RipRequest
{
    public required LibraryKind Kind { get; init; }
    public required IReadOnlyList<TitleInfo> Titles { get; init; }
    public required string Root { get; init; }

    /// <summary>The title that is the movie itself; the other titles go to extras. Movies only.</summary>
    public int? MainTitleId { get; init; }

    public MovieName? Movie { get; init; }
    public ExtraKind ExtrasKind { get; init; } = ExtraKind.Extras;

    public SeriesName? Series { get; init; }
    public int Season { get; init; } = 1;
    public int FirstEpisode { get; init; } = 1;

    /// <summary>Episode titles by episode number, from TVmaze or typed in. Missing ones are left out of the name.</summary>
    public IReadOnlyDictionary<int, string>? EpisodeTitles { get; init; }

    public EpisodeFileStyle EpisodeStyle { get; init; } = EpisodeFileStyle.TitleThenCode;

    /// <summary>For one checked title that holds several episodes: how many to split it into.</summary>
    public int? SplitInto { get; init; }
}

public static class RipPlanner
{
    /// <summary>
    /// Maps the chosen titles to Jellyfin paths. For a movie, the main title becomes the movie and
    /// the others go to an extras folder. For a TV show, titles are numbered in disc order from the
    /// first episode; season 0 numbers specials the same way.
    /// </summary>
    public static IReadOnlyList<PlannedTitle> Plan(RipRequest request)
    {
        var titles = request.Titles.OrderBy(t => t.Id).ToList();
        if (titles.Count == 0) return Array.Empty<PlannedTitle>();

        if (request.Kind == LibraryKind.Movie)
        {
            var movie = request.Movie ?? new MovieName("Untitled");
            var mainId = request.MainTitleId ?? titles.OrderByDescending(t => t.Duration).First().Id;
            return titles.Select(t => new PlannedTitle(t, t.Id == mainId
                    ? JellyfinNamer.MoviePath(request.Root, movie)
                    : JellyfinNamer.MovieExtraPath(request.Root, movie, request.ExtrasKind, ExtraName(t))))
                .ToList();
        }

        var series = request.Series ?? new SeriesName("Untitled");
        string Episode(int number) => JellyfinNamer.EpisodePath(request.Root, series, request.Season, number,
            episodeTitle: request.EpisodeTitles?.GetValueOrDefault(number), style: request.EpisodeStyle);

        if (request.SplitInto is >= 2 and var n && titles.Count == 1)
        {
            var targets = Enumerable.Range(request.FirstEpisode, n).Select(Episode).ToList();
            return [new PlannedTitle(titles[0], targets[0]) { SplitTargets = targets }];
        }

        return titles.Select((t, i) => new PlannedTitle(t, Episode(request.FirstEpisode + i))).ToList();
    }

    private static string ExtraName(TitleInfo t) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Title {t.Id:00}");
}
