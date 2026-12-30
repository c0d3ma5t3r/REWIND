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

    /// <summary>Each episode's title (such as "Rose"), by base target, for the progress list.</summary>
    public IReadOnlyDictionary<string, string>? EpisodeNames { get; init; }

    /// <summary>The names the title (or each of its episodes) is saved under, before <see cref="Output"/> places them.</summary>
    public IReadOnlyList<string> BaseTargets => SplitTargets ?? [TargetPath];

    /// <summary>Lossless, a smaller HEVC copy, or both (the lossless copy then in its own library folder).</summary>
    public OutputPlan Output { get; init; } = OutputPlan.LosslessOnly;

    /// <summary>Every file this title becomes.</summary>
    public IReadOnlyList<string> AllTargets => BaseTargets.SelectMany(t => Output.Files(t)).Select(f => f.Path).ToList();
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

    /// <summary>What each title is saved as; see <see cref="OutputPlan"/>.</summary>
    public Transcode.RipOutput Output { get; init; } = Transcode.RipOutput.Lossless;

    /// <summary>Where lossless copies go when <see cref="Output"/> is Both.</summary>
    public string? LosslessRoot { get; init; }

    /// <summary>The disc type, which sets the encode quality and DVD deinterlacing.</summary>
    public DiscType Source { get; init; } = DiscType.BluRay;
}

/// <summary>One file a rip saves, and whether it is the smaller (encoded) copy.</summary>
public sealed record OutputFile(string Path, bool Encoded);

/// <summary>
/// Where a rip's files go. Lossless or Smaller: one file at the planned name. Both: the smaller copy at the
/// planned name (Movies, Shows) and the lossless one at the same name under <see cref="LosslessRoot"/>
/// (Movies (lossless), Shows (lossless)), as Clark chose: Jellyfin can't group two versions of an
/// episode, so separate libraries keep either from showing twice.
/// </summary>
public sealed record OutputPlan(Transcode.RipOutput Mode, string Root = "", string? LosslessRoot = null, DiscType Source = DiscType.BluRay)
{
    public static readonly OutputPlan LosslessOnly = new(Transcode.RipOutput.Lossless);

    public bool Encodes => Mode != Transcode.RipOutput.Lossless;

    public IReadOnlyList<OutputFile> Files(string target) => Mode switch
    {
        Transcode.RipOutput.Smaller => [new OutputFile(target, true)],
        Transcode.RipOutput.Both => [new OutputFile(target, true), new OutputFile(InLosslessRoot(target), false)],
        _ => [new OutputFile(target, false)],
    };

    private string InLosslessRoot(string target) =>
        string.IsNullOrEmpty(LosslessRoot) ? throw new InvalidOperationException("Ripping both copies needs a lossless library folder.")
            : Path.Combine(LosslessRoot, Path.GetRelativePath(Root, target));

    /// <summary>"Movies" → "Movies (lossless)", beside it.</summary>
    public static string DefaultLosslessRoot(string root)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(root);
        return trimmed + " (lossless)";
    }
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
        var plan = PlanNames(request);
        if (request.Output == Transcode.RipOutput.Lossless) return plan;
        var output = new OutputPlan(request.Output, request.Root,
            request.LosslessRoot ?? OutputPlan.DefaultLosslessRoot(request.Root), request.Source);
        return plan.Select(p => p with { Output = output }).ToList();
    }

    private static IReadOnlyList<PlannedTitle> PlanNames(RipRequest request)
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
            string SlotPath(Metadata.EpisodeSlot e) => JellyfinNamer.EpisodePath(request.Root, series, e.Season, e.Episode, e.LastEpisode,
                episodeTitle: e.Title, style: request.EpisodeStyle);
            Dictionary<string, string> Names(IEnumerable<Metadata.EpisodeSlot> es) =>
                es.Where(e => !string.IsNullOrWhiteSpace(e.Title)).GroupBy(SlotPath).ToDictionary(g => g.Key, g => g.First().Title!);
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
                    return [new PlannedTitle(titles[0], targets[0]) { SplitTargets = targets, Sidecars = Sidecars(used), EpisodeNames = Names(used) }];
                }
            }
            else if (slots.Count >= titles.Count)
            {
                return titles.Select((t, i) => new PlannedTitle(t, SlotPath(slots[i])) { Sidecars = Sidecars([slots[i]]), EpisodeNames = Names([slots[i]]) }).ToList();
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
