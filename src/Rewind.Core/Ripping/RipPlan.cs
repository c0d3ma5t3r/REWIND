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

    /// <summary>Small files written next to a target once it is saved, such as a special's NFO, by target path.</summary>
    public IReadOnlyDictionary<string, Sidecar>? Sidecars { get; init; }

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

    /// <summary>
    /// The season and episode of each episode file, in order, when they don't simply count up in one
    /// season: a disc that runs from S01E13 through a special to S02E03. Overrides Season, FirstEpisode
    /// and EpisodeTitles. Specials (season 0) also get an NFO that says where they aired.
    /// </summary>
    public IReadOnlyList<Metadata.EpisodeSlot>? Episodes { get; init; }
}

/// <summary>A small text file saved beside an episode, such as <c>Name.nfo</c>.</summary>
public sealed record Sidecar(string Path, string Content);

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

        if (request.Episodes is { Count: > 0 } slots)
        {
            string SlotPath(Metadata.EpisodeSlot e) => JellyfinNamer.EpisodePath(request.Root, series, e.Season, e.Episode,
                episodeTitle: e.Title, style: request.EpisodeStyle);
            Dictionary<string, Sidecar>? Sidecars(IEnumerable<Metadata.EpisodeSlot> es)
            {
                var specials = es.Where(e => e.IsSpecial).ToList();
                return specials.Count == 0 ? null : specials.ToDictionary(SlotPath, e =>
                    new Sidecar(Path.ChangeExtension(SlotPath(e), ".nfo"), e.SpecialNfo()));
            }

            if (request.SplitInto is >= 2 and var parts && titles.Count == 1)
            {
                var used = slots.Take(parts).ToList();
                if (used.Count == parts)
                {
                    var targets = used.Select(SlotPath).ToList();
                    return [new PlannedTitle(titles[0], targets[0]) { SplitTargets = targets, Sidecars = Sidecars(used) }];
                }
            }
            else if (slots.Count >= titles.Count)
            {
                return titles.Select((t, i) => new PlannedTitle(t, SlotPath(slots[i])) { Sidecars = Sidecars([slots[i]]) }).ToList();
            }
        }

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
