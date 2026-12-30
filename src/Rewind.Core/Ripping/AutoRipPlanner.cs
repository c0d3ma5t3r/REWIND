using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Rewind.Core.Discs;
using Rewind.Core.Metadata;
using Rewind.Core.Naming;
using Rewind.Core.Transcode;

namespace Rewind.Core.Ripping;

/// <summary>What auto-rip saves each inserted disc as, and where.</summary>
public sealed record AutoRipSettings(
    LibraryKind Kind,
    string MoviesRoot,
    string ShowsRoot,
    BatchTitles MovieTitles = BatchTitles.MainFeature,
    TimeSpan MinLength = default,
    BatchShow? Show = null,
    RipOutput Output = RipOutput.Lossless,
    string? MoviesLosslessRoot = null,
    string? ShowsLosslessRoot = null)
{
    /// <summary>Why the start of a TV disc may be wrong (see <see cref="DiscOrder"/>): holds the disc.</summary>
    public string? OrderDoubt { get; init; }

    /// <summary>Episodes of the show that other discs already use and can't be renumbered, with the disc: "S01E03" → "SHOW_D1".</summary>
    public IReadOnlyDictionary<string, string> UsedEpisodes { get; init; } = new Dictionary<string, string>();

    /// <summary>The episodes this disc was saved as before (see <see cref="RipHistory"/>): it gets them again.</summary>
    public RememberedNumbers? Remembered { get; init; }
}

/// <summary>What was typed by hand on an episode's row, so that lining the disc up again keeps it.</summary>
[Flags]
public enum TypedByHand
{
    None = 0,
    Number = 1,
    Title = 2,
}

/// <summary>
/// An auto-ripped disc's suggested names and why it needs a look, kept with the held files (as JSON in
/// <see cref="RipJob.ReviewData"/>) and edited on the review list before the files are saved.
/// </summary>
public sealed record ReviewNotes
{
    public LibraryKind Kind { get; init; }
    public string DiscLabel { get; init; } = string.Empty;
    public DiscType Source { get; init; }

    public string MoviesRoot { get; init; } = string.Empty;
    public string ShowsRoot { get; init; } = string.Empty;
    public RipOutput Output { get; init; }
    public string? MoviesLosslessRoot { get; init; }
    public string? ShowsLosslessRoot { get; init; }
    public EpisodeFileStyle EpisodeStyle { get; init; }

    public string MovieTitle { get; init; } = string.Empty;
    public int? MovieYear { get; init; }
    public string? MovieImdbId { get; init; }
    public int? MainTitleId { get; init; }

    /// <summary>The titles saved when it is a movie: the main feature, plus extras when asked for.</summary>
    public IReadOnlyList<int> MovieTitleIds { get; init; } = [];

    public string SeriesTitle { get; init; } = string.Empty;
    public int? SeriesYear { get; init; }
    public string? SeriesImdbId { get; init; }

    /// <summary>The titles saved as episodes, in disc order (one title when it is split at chapters).</summary>
    public IReadOnlyList<int> EpisodeTitleIds { get; init; } = [];

    public int? SplitInto { get; init; }

    /// <summary>One per episode file, in order.</summary>
    public IReadOnlyList<EpisodeSlot> Episodes { get; init; } = [];

    /// <summary>Whether each episode's length matches TVmaze (null: unknown), parallel to <see cref="Episodes"/>.</summary>
    public IReadOnlyList<bool?> LengthMatches { get; init; } = [];

    /// <summary>What was typed by hand, parallel to <see cref="Episodes"/>.</summary>
    public IReadOnlyList<TypedByHand> Typed { get; init; } = [];

    /// <summary>The series name the episodes were last looked up under; null when it is still <see cref="SeriesTitle"/>.</summary>
    public string? LookedUpSeries { get; init; }

    /// <summary>Why the disc needs a look; empty when the suggestion is a clear match.</summary>
    public IReadOnlyList<string> Flags { get; init; } = [];

    /// <summary>Titles that were not read (play-all, short extras), for information.</summary>
    public IReadOnlyList<string> LeftOut { get; init; } = [];

    /// <summary>
    /// True when a wrong guess about the show (another series, or a movie) is likely, so the next disc's
    /// episode count was not moved on.
    /// </summary>
    public bool ShowInDoubt { get; init; }

    /// <summary>Compare the episodes' subtitles with known ones once the disc is read.</summary>
    public bool CheckSubtitles { get; init; }

    /// <summary>What the subtitles said, parallel to <see cref="Episodes"/>; empty until they are checked.</summary>
    public IReadOnlyList<Subtitles.EpisodeCheck> SubtitleChecks { get; init; } = [];

    /// <summary>
    /// The disc is only held for the subtitle check, and saved after it when <see cref="CanSaveUnasked"/>:
    /// clear matches when the setting allows it, and rips named by hand.
    /// </summary>
    public bool SaveAfterCheck { get; init; }

    public bool IsClear => Flags.Count == 0;

    /// <summary>
    /// After the check: nothing contradicts the names, and either nothing was flagged before or the
    /// subtitles confirm every episode, which settles doubts about lengths and numbering. A disc that may
    /// be of another show still waits, since the discs after it depend on the answer.
    /// </summary>
    public bool CanSaveUnasked
    {
        get
        {
            if (!SaveAfterCheck || Kind != LibraryKind.TvShow || Episodes.Count == 0) return false;
            var states = Episodes.Select((e, i) => i < SubtitleChecks.Count ? SubtitleChecks[i].StateFor(e) : Subtitles.EpisodeCheckState.Unknown).ToList();
            if (states.Contains(Subtitles.EpisodeCheckState.Mismatch)) return false;
            return IsClear || (!ShowInDoubt && states.All(s => s == Subtitles.EpisodeCheckState.Confirmed));
        }
    }

    public string Root => Kind == LibraryKind.TvShow ? ShowsRoot : MoviesRoot;

    public string? LosslessRoot => Kind == LibraryKind.TvShow ? ShowsLosslessRoot : MoviesLosslessRoot;

    /// <summary>The length of each episode, parallel to <see cref="Episodes"/>, from the titles that were read.</summary>
    public IReadOnlyList<TimeSpan> EpisodeLengths(IReadOnlyList<TitleInfo> read)
    {
        var titles = EpisodeTitleIds.Select(id => read.FirstOrDefault(t => t.Id == id)).OfType<TitleInfo>().ToList();
        return SplitInto is >= 2 and var n && titles.Count == 1
            ? Enumerable.Repeat(titles[0].Duration / n, n).ToList()
            : titles.Select(t => t.Duration).ToList();
    }

    public string ToJson() => JsonSerializer.Serialize(this);

    public static ReviewNotes? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<ReviewNotes>(json); }
        catch (JsonException) { return null; }
    }

    /// <summary>The rip request these notes describe, over the titles that were read.</summary>
    public RipRequest ToRequest(IReadOnlyList<TitleInfo> read)
    {
        var byId = read.ToDictionary(t => t.Id);
        if (Kind == LibraryKind.TvShow)
        {
            return new RipRequest
            {
                Kind = LibraryKind.TvShow,
                Titles = EpisodeTitleIds.Where(byId.ContainsKey).Select(id => byId[id]).ToList(),
                Root = ShowsRoot,
                Series = new SeriesName(SeriesTitle, SeriesYear, SeriesImdbId),
                Season = Episodes.FirstOrDefault()?.Season ?? 1,
                FirstEpisode = Episodes.FirstOrDefault()?.Episode ?? 1,
                EpisodeStyle = EpisodeStyle,
                SplitInto = SplitInto,
                Episodes = Episodes,
                Output = Output,
                LosslessRoot = ShowsLosslessRoot,
                Source = Source,
            };
        }
        return new RipRequest
        {
            Kind = LibraryKind.Movie,
            Titles = MovieTitleIds.Where(byId.ContainsKey).Select(id => byId[id]).ToList(),
            Root = MoviesRoot,
            MainTitleId = MainTitleId,
            Movie = new MovieName(MovieTitle, MovieYear, MovieImdbId),
            Output = Output,
            LosslessRoot = MoviesLosslessRoot,
            Source = Source,
        };
    }
}

/// <summary>An auto-rip decision: the job to queue (held for review unless clear and allowed), or why the disc is skipped.</summary>
/// <param name="Remembered">The disc got the episodes it was saved as before.</param>
public sealed record AutoRipPlan(RipJob? Job, ReviewNotes? Notes, string? SkipReason, int? NextSeason = null, int? NextEpisode = null, bool Remembered = false)
{
    public static AutoRipPlan Skip(string why) => new(null, null, why);
}

/// <summary>
/// Plans auto-rip: reads what the disc most likely is, suggests names, and lists anything that should
/// hold the files for a look before they are named: episode lengths that don't match TVmaze, no TVmaze
/// match, a disc label naming another season or series, a disc that looks like a movie in a TV run (or
/// TV in a movie run), or one long title split at chapters. Reading the disc doesn't depend on the names,
/// so a held disc is read anyway, with the titles either reading would need. With the subtitle check on,
/// every TV disc is held until its episodes' subtitles have been compared.
/// </summary>
public static partial class AutoRipPlanner
{
    public static AutoRipPlan Plan(string device, DiscInfo disc, AutoRipSettings settings, EpisodeFileStyle style, bool saveClearMatches, bool checkSubtitles = false)
    {
        if (disc.MainFeature is not { } main) return AutoRipPlan.Skip("no titles found");
        var label = disc.Name ?? disc.VolumeLabel ?? string.Empty;
        var guess = EpisodeDetector.Detect(disc.Titles, settings.Kind == LibraryKind.TvShow ? settings.Show?.Guide?.UsualRuntime : null);
        var minLength = settings.MinLength > TimeSpan.Zero ? settings.MinLength : TimeSpan.FromMinutes(10);
        var movieIds = settings.MovieTitles == BatchTitles.MainFeature
            ? [main.Id]
            : disc.Titles.Where(t => t.Id == main.Id || t.Duration >= minLength).Select(t => t.Id).ToList();
        var movieName = JellyfinNamer.TitleFromLabel(label);
        var flags = new List<string>();
        var leftOut = guess.PlayAll.Select(t => $"Title {t.Id} ({Len(t.Duration)}): plays all the episodes in one")
            .Concat(guess.Unsure.Select(t => $"Title {t.Id} ({Len(t.Duration)}): not the length of an episode")).ToList();

        var notes = new ReviewNotes
        {
            Kind = settings.Kind,
            DiscLabel = label,
            Source = disc.Type,
            MoviesRoot = settings.MoviesRoot,
            ShowsRoot = settings.ShowsRoot,
            Output = settings.Output,
            MoviesLosslessRoot = settings.MoviesLosslessRoot,
            ShowsLosslessRoot = settings.ShowsLosslessRoot,
            EpisodeStyle = style,
            MovieTitle = string.IsNullOrWhiteSpace(movieName) ? disc.DisplayName : movieName,
            MainTitleId = main.Id,
            MovieTitleIds = movieIds,
        };
        int? nextSeason = null, nextEpisode = null;
        var remembered = false;

        if (settings.Kind == LibraryKind.Movie)
        {
            if (IsGeneric(label)) flags.Add($"The disc label \"{label}\" gives no movie name: type it.");
            if (LooksLikeTv(guess))
            {
                flags.Add($"Looks like a TV disc: {guess.Episodes.Count} titles of about {Len(Median(guess.Episodes))}. Switch it to TV show if so.");
                notes = notes with { EpisodeTitleIds = guess.Episodes.Select(t => t.Id).ToList() };
            }
        }
        else
        {
            if (settings.Show is not { } show || string.IsNullOrWhiteSpace(show.Series.Title))
                return AutoRipPlan.Skip("type the show's name first");
            notes = notes with { SeriesTitle = show.Series.Title, SeriesYear = show.Series.Year, SeriesImdbId = show.Series.ImdbId };

            var tv = BatchPlanner.PlanTv(device, disc, settings.ShowsRoot, show, settings.Output, settings.ShowsLosslessRoot);
            if (tv is null)
            {
                // No episodes: most likely a movie (or a disc of extras) in the middle of a TV run.
                flags.Add($"No episodes found; the longest title is {Len(main.Duration)}. Saved as a movie unless you change it.");
                notes = notes with { Kind = LibraryKind.Movie, ShowInDoubt = true };
            }
            else
            {
                var slots = tv.Matches.Select(m => m.Slot).ToList();
                notes = notes with
                {
                    // The main feature of a TV disc is usually its play-all title: reading it would double the time.
                    MovieTitleIds = [],
                    EpisodeTitleIds = tv.Job.Titles.Select(t => t.Title.Id).ToList(),
                    SplitInto = tv.Job.Titles.Count == 1 && tv.Job.Titles[0].SplitTargets is { Count: > 1 } parts ? parts.Count : null,
                    Episodes = slots,
                    LengthMatches = tv.Matches.Select(m => m.LengthMatches).ToList(),
                };
                var matches = tv.Matches;
                // Saved before under these names: the same disc again (a re-rip, a swap) gets them again, wherever it goes in.
                remembered = settings.Remembered is { } r && r.Fits(disc, show.Series.Title);
                if (remembered)
                {
                    var r2 = settings.Remembered!;
                    notes = notes with { EpisodeTitleIds = r2.TitleIds, SplitInto = r2.SplitInto, Episodes = r2.Episodes };
                    var lengths = notes.EpisodeLengths(disc.Titles);
                    matches = r2.Episodes.Select((e, i) => new EpisodeMatch(e, i < lengths.Count ? lengths[i] : TimeSpan.Zero,
                        e.Runtime is null || i >= lengths.Count ? null : EpisodeGuide.Fits(e.Runtime, lengths[i]))).ToList();
                    slots = r2.Episodes.ToList();
                    notes = notes with { LengthMatches = matches.Select(m => m.LengthMatches).ToList() };
                }
                if (guess.Layout == EpisodeLayout.OneTitle)
                    flags.Add($"{OneTitleFlag}({Len(main.Duration)}) split at chapters into {notes.SplitInto} episodes: check the count (or is it a movie?).");
                if (settings.OrderDoubt is { } doubt && !remembered) flags.Add(doubt);
                foreach (var t in guess.Unsure)
                    flags.Add($"{UnsureFlag}{t.Id} ({Len(t.Duration)}): it wasn't read, as it isn't the length of the other episodes. If it is one, rip it on its own.");
                if (guess.MaybePlayAll is { } maybe)
                    flags.Add($"{UnsureFlag}{maybe.Id} ({Len(maybe.Duration)}): it is as long as the other two together, so it may play both in one instead of being a two-parter.");
                if (slots.SelectMany(x => x.Parts()).FirstOrDefault(x => settings.UsedEpisodes.ContainsKey(x.Code)) is { } used)
                    flags.Add($"{DiscOrder.DoubtPrefix}{used.Code} is already an episode of {settings.UsedEpisodes[used.Code]}. One of the two discs is numbered wrong.");
                if (!remembered && FirstTitleDoubt(show.Season, show.NextEpisode, matches) is { } first) flags.Add(first);
                flags.AddRange(NameFlags(label, show.Series.Title, show.Guide, matches, tv.TakenSpecials));
                var otherSeries = LooksLikeAnotherSeries(label, show.Series.Title);

                if (!otherSeries && !remembered)
                {
                    nextSeason = tv.NextSeason;
                    nextEpisode = tv.NextEpisode;
                }
                else if (!otherSeries && EpisodeSlot.Ends(slots).Last is { } last)
                {
                    (nextSeason, nextEpisode) = show.Guide?.NextAfter(last) ?? (last.Season, last.Episode + 1);
                }
                notes = notes with { ShowInDoubt = otherSeries };
                // One long title under a label that isn't the show's: more likely a movie.
                if (otherSeries && guess.Layout == EpisodeLayout.OneTitle)
                    notes = notes with { Kind = LibraryKind.Movie, MovieTitleIds = notes.EpisodeTitleIds };
            }
        }

        var check = checkSubtitles && notes.Kind == LibraryKind.TvShow;
        notes = notes with { Flags = flags, LeftOut = leftOut, CheckSubtitles = check, SaveAfterCheck = check && saveClearMatches };
        var hold = check || !(saveClearMatches && notes.IsClear);

        // Held: read every title either reading needs. Clear and saved straight away: the suggested plan.
        var readIds = notes.MovieTitleIds.Concat(notes.EpisodeTitleIds).Distinct().ToList();
        if (notes.Kind == LibraryKind.TvShow && !hold) readIds = notes.EpisodeTitleIds.ToList();
        else if (notes.Kind == LibraryKind.Movie && !hold) readIds = notes.MovieTitleIds.ToList();
        var byId = disc.Titles.ToDictionary(t => t.Id);
        var read = readIds.Where(byId.ContainsKey).OrderBy(id => id).Select(id => byId[id]).ToList();

        RipJob job;
        if (hold)
        {
            job = new RipJob(device, disc.DisplayName, notes.Root, read.Select(t => new PlannedTitle(t, string.Empty)).ToList())
            {
                Automatic = true,
                HoldForReview = true,
                ReviewData = notes.ToJson(),
            };
        }
        else
        {
            job = new RipJob(device, disc.DisplayName, notes.Root, RipPlanner.Plan(notes.ToRequest(read))) { Automatic = true };
        }
        return new AutoRipPlan(job, notes, null, nextSeason, nextEpisode, remembered);
    }

    // Doubts only a look at the disc settles, kept when its names are looked up again.
    private const string OneTitleFlag = "One long title ";
    private const string UnsureFlag = "Not sure about title ";
    private const string FirstTitleFlag = "The first title ";

    private static bool IsAboutTitles(string flag) =>
        flag.StartsWith(OneTitleFlag, StringComparison.Ordinal) || flag.StartsWith(UnsureFlag, StringComparison.Ordinal);

    /// <summary>The disc starts with a special, going by length alone: a feature-length season opener looks the same.</summary>
    private static string? FirstTitleDoubt(int season, int episode, IReadOnlyList<EpisodeMatch> matches) =>
        season > 0 && matches is [{ Slot.IsSpecial: true } first, ..]
            ? $"{FirstTitleFlag}({Len(first.Length)}) matches the special {first.Slot.Title} by length. If it's a long first episode instead, it's S{season:00}E{episode:00} and the ones after it move up by one."
            : null;

    /// <summary>
    /// A held TV disc's notes numbered again from another start, because a disc before it turned out to end
    /// elsewhere, with the doubts that are left.
    /// </summary>
    /// <param name="orderSettled">The disc before it is known and certain, so doubts about the order go.</param>
    public static ReviewNotes Renumber(ReviewNotes notes, IReadOnlyList<TimeSpan> lengths, int season, int episode,
        EpisodeGuide? guide, IReadOnlyList<TakenSpecial> taken, bool orderSettled)
    {
        var matches = guide?.Assign(season, episode, lengths, taken) ?? EpisodeGuide.Sequential(season, episode, lengths);
        // Specials count up from the library's Season 00 and other discs on their way, not TVmaze's list.
        matches = SpecialNumbers.Renumber(matches, taken);
        var flags = notes.Flags.Where(f => IsAboutTitles(f) || (!orderSettled && DiscOrder.IsDoubt(f))).ToList();
        if (FirstTitleDoubt(season, episode, matches) is { } first) flags.Add(first);
        flags.AddRange(NameFlags(notes.DiscLabel, notes.SeriesTitle, guide, matches, taken));
        return notes with
        {
            Episodes = matches.Select(m => m.Slot).ToList(),
            LengthMatches = matches.Select(m => m.LengthMatches).ToList(),
            Typed = [],
            Flags = flags,
        };
    }

    /// <summary>What looks off about the names given to a TV disc's titles.</summary>
    private static List<string> NameFlags(string label, string series, EpisodeGuide? guide, IReadOnlyList<EpisodeMatch> matches, IReadOnlyList<TakenSpecial> taken)
    {
        var flags = new List<string>();
        var slots = matches.Select(m => m.Slot).ToList();
        if (guide is null) flags.Add("No TVmaze match: episodes are numbered in order, without titles.");
        // Numbered past what TVmaze lists: a season that ended, or a mixed volume. Never saved unasked.
        if (guide is not null && slots.FirstOrDefault(x => !x.IsSpecial && !guide.Lists(x)) is { } unknown)
            flags.Add(guide.SeasonLength(unknown.Season) is > 0 and var count
                ? $"{unknown.Code} isn't on TVmaze: season {unknown.Season} has {count} episodes. Is this disc from the next season?"
                : $"{unknown.Code} isn't on TVmaze. Check the season and episode numbers.");
        var twice = matches.Where(m => !m.Slot.IsDouble && !m.Slot.IsSpecial && IsTwoLong(m, matches)).ToList();
        foreach (var m in twice)
            flags.Add($"{m.Slot.Code} is {Len(m.Length)}, as long as two episodes. If it holds two, type both numbers: {m.Slot.Episode}-{m.Slot.Episode + 1}.");
        foreach (var m in matches.Where(m => m.LengthMatches == false).Except(twice))
            flags.Add($"{m.Slot.Code} is {Len(m.Length)}, but TVmaze lists {m.Slot.Runtime?.TotalMinutes:0} min.");
        // Specials on this disc are accounted for too.
        var used = taken.Concat(slots.Where(x => x.IsSpecial).Select(x => new TakenSpecial(x.Episode, x.Title))).ToList();
        foreach (var m in matches)
            if (guide?.Lookalike(m.Slot, m.Length, used) is { } special)
                flags.Add($"{m.Slot.Code} could also be the special {special.Title}, which is as long and aired just before it. Check which one it is.");

        var seasons = slots.Where(x => !x.IsSpecial).Select(x => x.Season).Distinct().ToList();
        if (SeasonInLabel(label) is { } labelSeason && seasons.Count > 0 && !seasons.Contains(labelSeason))
            flags.Add($"The disc label \"{label}\" says season {labelSeason}, but the next episode is {slots[0].Code}.");
        if (LooksLikeAnotherSeries(label, series))
            flags.Add($"The disc label \"{label}\" doesn't look like {series}. Is it another series?");
        return flags;
    }

    /// <summary>Whether a title is as long as two of the disc's other episodes.</summary>
    private static bool IsTwoLong(EpisodeMatch match, IReadOnlyList<EpisodeMatch> all)
    {
        var others = all.Where(o => o != match && !o.Slot.IsDouble).Select(o => o.Length).Order().ToList();
        return others.Count > 0 && others[(others.Count - 1) / 2] is var usual && match.Length >= usual * 1.85 && match.Length <= usual * 2.15;
    }

    private static bool LooksLikeAnotherSeries(string label, string series) => !IsGeneric(label) && !LabelMatchesSeries(label, series);

    /// <summary>
    /// A held TV disc's notes with its episodes lined up with TVmaze again (<see cref="EpisodeGuide.Realign"/>),
    /// after its series or some of its numbers were corrected, and with the doubts that are left. What the
    /// subtitles said is kept while the series is the same.
    /// </summary>
    /// <param name="notes">The notes as they are on the list now.</param>
    /// <param name="lengths">The length of each episode, parallel to <see cref="ReviewNotes.Episodes"/>.</param>
    public static ReviewNotes Realign(ReviewNotes notes, EpisodeGuide guide, IReadOnlyList<TimeSpan> lengths, IReadOnlyList<TakenSpecial> taken)
    {
        var sameSeries = notes.LookedUpSeries is null || SameName(notes.LookedUpSeries, notes.SeriesTitle);
        var checks = sameSeries ? notes.SubtitleChecks : [];
        var rows = notes.Episodes.Select((slot, i) =>
        {
            var typed = i < notes.Typed.Count ? notes.Typed[i] : TypedByHand.None;
            var confirmed = i < checks.Count && checks[i].StateFor(slot) == Subtitles.EpisodeCheckState.Confirmed;
            return new EpisodeRow(slot, i < lengths.Count ? lengths[i] : TimeSpan.Zero, confirmed || typed.HasFlag(TypedByHand.Number), typed.HasFlag(TypedByHand.Title));
        }).ToList();
        var matches = guide.Realign(rows, taken);

        var firstStays = rows.Count > 0 && !rows[0].IsFixed && matches[0].Slot.Code == rows[0].Slot.Code;
        var flags = notes.Flags.Where(f => IsAboutTitles(f)
                                           || (firstStays && f.StartsWith(FirstTitleFlag, StringComparison.Ordinal))).ToList();
        flags.AddRange(NameFlags(notes.DiscLabel, notes.SeriesTitle, guide, matches, taken));
        return notes with
        {
            Episodes = matches.Select(m => m.Slot).ToList(),
            LengthMatches = matches.Select(m => m.LengthMatches).ToList(),
            SubtitleChecks = checks,
            Flags = flags,
            ShowInDoubt = LooksLikeAnotherSeries(notes.DiscLabel, notes.SeriesTitle),
            LookedUpSeries = notes.SeriesTitle,
        };
    }

    /// <summary>
    /// The episodes a held disc's subtitles name, when they are certain enough to fill in unasked: every row
    /// matches an episode, no two the same, and none of the rows it changes was numbered by hand. Null when
    /// that isn't so, or the names are right already. A disc may store its episodes in any order.
    /// </summary>
    public static IReadOnlyList<EpisodeSlot>? NamedBySubtitles(ReviewNotes notes)
    {
        if (notes.Episodes.Count == 0 || notes.SubtitleChecks.Count != notes.Episodes.Count) return null;
        var result = new List<EpisodeSlot>();
        for (var i = 0; i < notes.Episodes.Count; i++)
        {
            if (notes.SubtitleChecks[i].Match is not { } match) return null;
            // A right name stays as it is: a special keeps its number in the library, and a title typed by hand its wording.
            if (Subtitles.EpisodeCheck.Same(match, notes.Episodes[i])) match = notes.Episodes[i];
            else if (i < notes.Typed.Count && notes.Typed[i].HasFlag(TypedByHand.Number)) return null;
            if (result.Any(r => r.Parts().Any(a => match.Parts().Any(b => Subtitles.EpisodeCheck.Same(a, b))))) return null;
            result.Add(match);
        }
        return result.SequenceEqual(notes.Episodes) ? null : result;
    }

    public static bool SameName(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A run of episode-length titles: three or more, none over 70 minutes unless a "play all" title shows
    /// that the disc holds episodes.
    /// </summary>
    public static bool LooksLikeTv(EpisodeGuess guess) =>
        guess.Layout == EpisodeLayout.SeparateTitles
        && guess.Episodes.Count(t => t.Duration <= TimeSpan.FromMinutes(70)) >= 3
        && (guess.PlayAll.Count > 0 || guess.Episodes.All(t => t.Duration <= TimeSpan.FromMinutes(70)));

    /// <summary>Labels that name nothing: "DVD_VIDEO", "DISC_1", "BDROM".</summary>
    public static bool IsGeneric(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return true;
        var letters = new string(label.Where(char.IsLetter).ToArray()).ToUpperInvariant();
        return letters is "" or "DVD" or "DVDVIDEO" or "VIDEO" or "VIDEOTS" or "DISC" or "DISK" or "D" or "BD" or "BDROM"
            or "BLURAY" or "BLURAYDISC" or "DVDROM" or "LABEL" or "VOLUME" or "VOL";
    }

    /// <summary>"DOCTOR_WHO_S1_D4" → 1, "FRIENDS SEASON 3" → 3; null when the label names no season.</summary>
    public static int? SeasonInLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        var m = SeasonPattern().Match(label);
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : null;
    }

    /// <summary>
    /// Whether a disc label could belong to the series: it holds a word of the name (3+ letters, not "the"
    /// or "and"), or the name's initials ("DW" for Doctor Who).
    /// </summary>
    public static bool LabelMatchesSeries(string label, string series)
    {
        var labelWords = Words(label);
        var labelLetters = string.Concat(labelWords);
        var seriesWords = Words(series).Where(w => w.Length >= 3 && w is not ("THE" or "AND")).ToList();
        if (seriesWords.Count == 0) return true;
        if (seriesWords.Any(w => labelLetters.Contains(w, StringComparison.Ordinal))) return true;
        var initials = string.Concat(Words(series).Select(w => w[0]));
        return initials.Length >= 2 && labelWords.Contains(initials);
    }

    private static List<string> Words(string s) =>
        WordPattern().Matches(s.ToUpperInvariant()).Select(m => m.Value).ToList();

    private static string Len(TimeSpan t) => t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);

    private static TimeSpan Median(IReadOnlyList<TitleInfo> titles)
    {
        var sorted = titles.Select(t => t.Duration).Order().ToList();
        return sorted.Count == 0 ? TimeSpan.Zero : sorted[sorted.Count / 2];
    }

    [GeneratedRegex(@"(?:^|[^A-Z0-9])(?:S|SEASON|SERIES)[ _.-]?0*(\d{1,2})(?![0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonPattern();

    [GeneratedRegex(@"[A-Z]+")]
    private static partial Regex WordPattern();
}
