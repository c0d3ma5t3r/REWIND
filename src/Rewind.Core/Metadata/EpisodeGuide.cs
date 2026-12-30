using System.Globalization;
using System.Text;
using System.Security;

namespace Rewind.Core.Metadata;

/// <summary>
/// One episode as Jellyfin files it. A special is in season 0; <see cref="AirsBeforeSeason"/> and
/// <see cref="AirsBeforeEpisode"/> say where it aired, so Jellyfin can play it in place.
/// </summary>
public sealed partial record EpisodeSlot(int Season, int Episode, string? Title = null, TimeSpan? Runtime = null,
    int? AirsBeforeSeason = null, int? AirsBeforeEpisode = null, int? AirsAfterSeason = null)
{
    public bool IsSpecial => Season == 0;

    /// <summary>The second episode when one title holds two, as a two-parter shown in one go; null for one episode.</summary>
    public int? LastEpisode { get; init; }

    /// <summary>The last episode in the title, which is <see cref="Episode"/> unless it holds two.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int End => LastEpisode is { } last && last > Episode ? last : Episode;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsDouble => End > Episode;

    /// <summary>"S04E25", or "S04E25-E26" for a title that holds two.</summary>
    public string Code => string.Create(CultureInfo.InvariantCulture, $"S{Season:00}E{Episode:00}") + (IsDouble ? string.Create(CultureInfo.InvariantCulture, $"-E{End:00}") : "");

    /// <summary>Each episode in the title by itself.</summary>
    public IReadOnlyList<EpisodeSlot> Parts() => IsDouble
        ? Enumerable.Range(Episode, End - Episode + 1).Select(n => new EpisodeSlot(Season, n)).ToList()
        : [this];

    /// <summary>The first and last regular episode by number; a disc may store them in another order.</summary>
    public static (EpisodeSlot? First, EpisodeSlot? Last) Ends(IEnumerable<EpisodeSlot> slots)
    {
        var regular = slots.Where(s => !s.IsSpecial).ToList();
        return (regular.MinBy(s => (s.Season, s.Episode)), regular.MaxBy(s => (s.Season, s.End)));
    }

    /// <summary>
    /// What a disc holds, from the lowest to the highest number whatever order it stores them in:
    /// "S02E01–S02E04", or one code for one episode. Specials only show when there is nothing else. Empty for none.
    /// </summary>
    public static string RangeOf(IEnumerable<EpisodeSlot> slots)
    {
        var all = slots.ToList();
        if (all.Count == 0) return string.Empty;
        var shown = all.Any(s => !s.IsSpecial) ? all.Where(s => !s.IsSpecial).ToList() : all;
        var (first, last) = (shown.MinBy(s => (s.Season, s.Episode))!, shown.MaxBy(s => (s.Season, s.End))!);
        return first.Code == last.Code ? first.Code : $"{first.Code}–{last.Code}";
    }

    /// <summary>Two episodes that follow each other as one, under the name they share: "To Hell... and Back" for its (1) and (2).</summary>
    public static EpisodeSlot Join(EpisodeSlot first, EpisodeSlot last) => first with
    {
        LastEpisode = last.Episode,
        Title = PartOf(first.Title) is { } a && PartOf(last.Title) is { } b && SameText(a.Name, b.Name) ? a.Name
            : string.IsNullOrWhiteSpace(first.Title) || string.IsNullOrWhiteSpace(last.Title) ? null : $"{first.Title} and {last.Title}",
        Runtime = first.Runtime + last.Runtime,
    };

    /// <summary>Whether the names say that these are the parts of one story, one after the other.</summary>
    public static bool ArePair(EpisodeSlot first, EpisodeSlot second) =>
        !first.IsSpecial && first.Season == second.Season && second.Episode == first.Episode + 1
        && PartOf(first.Title) is { } a && PartOf(second.Title) is { } b && b.Number == a.Number + 1 && SameText(a.Name, b.Name);

    private static bool SameText(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>"The Fisher King (1)" and "The Fisher King, Part One" → "The Fisher King", 1.</summary>
    private static (string Name, int Number)? PartOf(string? title)
    {
        if (title is null || PartPattern().Match(title.Trim()) is not { Success: true, Groups: var g }) return null;
        return g["n"].Value.ToUpperInvariant() switch
        {
            "1" or "ONE" or "I" => (g["name"].Value, 1),
            "2" or "TWO" or "II" => (g["name"].Value, 2),
            "3" or "THREE" or "III" => (g["name"].Value, 3),
            _ => null,
        };
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?<name>.+?)[\s,:;\u2013-]*(?:\((?:part|pt\.?)?\s*(?<n>[123]|one|two|three|i{1,3})\)|\b(?:part|pt\.?)\s+(?<n>[123]|one|two|three|i{1,3}))$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex PartPattern();

    /// <summary>
    /// A Jellyfin episode NFO for a special: its title, number and where it aired. With "Display
    /// specials within their series they aired in" (Dashboard › Libraries › Display), Jellyfin plays it there.
    /// </summary>
    public string SpecialNfo()
    {
        var sb = new StringBuilder();
        sb.AppendLine("""<?xml version="1.0" encoding="utf-8" standalone="yes"?>""");
        sb.AppendLine("<episodedetails>");
        if (!string.IsNullOrWhiteSpace(Title)) sb.AppendLine($"  <title>{SecurityElement.Escape(Title)}</title>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  <season>{Season}</season>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  <episode>{Episode}</episode>");
        if (AirsAfterSeason is { } after) sb.AppendLine(CultureInfo.InvariantCulture, $"  <airsafter_season>{after}</airsafter_season>");
        if (AirsBeforeSeason is { } s) sb.AppendLine(CultureInfo.InvariantCulture, $"  <airsbefore_season>{s}</airsbefore_season>");
        // Before episode 1 the season alone is enough: Jellyfin puts the special at the season's start.
        if (AirsBeforeEpisode is > 1 and var e) sb.AppendLine(CultureInfo.InvariantCulture, $"  <airsbefore_episode>{e}</airsbefore_episode>");
        sb.AppendLine("</episodedetails>");
        return sb.ToString();
    }
}

/// <summary>
/// A show's episodes in airing order, regular episodes and specials together, as a disc that runs from
/// the end of one season into the next holds them. Built from TVmaze, which lists specials without a
/// number in the season they aired after; here they are numbered in season 0 in airing order and
/// placed before the next regular episode.
/// </summary>
public sealed class EpisodeGuide
{
    public EpisodeGuide(IReadOnlyList<TvEpisode> episodes)
    {
        var slots = new List<EpisodeSlot>();
        var special = 0;
        for (var i = 0; i < episodes.Count; i++)
        {
            var e = episodes[i];
            TimeSpan? runtime = e.Runtime is > 0 and var m ? TimeSpan.FromMinutes(m) : null;
            if (e.Number is { } n && e.Season > 0)
            {
                slots.Add(new EpisodeSlot(e.Season, n, e.Name, runtime));
                continue;
            }
            special++;
            var next = episodes.Skip(i + 1).FirstOrDefault(x => x.Number is not null && x.Season > 0);
            var previous = episodes.Take(i).LastOrDefault(x => x.Number is not null && x.Season > 0);
            slots.Add(next is not null
                ? new EpisodeSlot(0, special, e.Name, runtime, next.Season, next.Number)
                : new EpisodeSlot(0, special, e.Name, runtime, AirsAfterSeason: previous?.Season));
        }
        Slots = slots;
    }

    /// <summary>Every episode in airing order.</summary>
    public IReadOnlyList<EpisodeSlot> Slots { get; }

    public int IndexOf(int season, int episode) =>
        Slots.ToList().FindIndex(s => s.Season == season && s.Episode == episode);

    /// <summary>
    /// Gives each title on the disc an episode, in disc order, starting at <paramref name="season"/> ×
    /// <paramref name="episode"/> and following airing order into later seasons. A special is taken only
    /// when the title is about its length (a short special, such as a 7-minute mini-episode, is usually an
    /// extra rather than a title of its own), so a disc moves from S01E13 past it to S02E01.
    /// Past the guide's end, numbering goes on in the last season.
    /// A special that aired before the first regular episode is passed over when it is in
    /// <paramref name="taken"/>: an earlier disc had it, so a title of its length is the season's long opener
    /// (The Day of the Doctor and Deep Breath, which follows it, both run 77 minutes).
    /// With <paramref name="exactStart"/>, for a start the user typed, the first title is that episode
    /// whatever its length, and specials before it aren't considered.
    /// </summary>
    public IReadOnlyList<EpisodeMatch> Assign(int season, int episode, IReadOnlyList<TimeSpan> lengths,
        IReadOnlyList<TakenSpecial>? taken = null, bool exactStart = false)
    {
        var result = new List<EpisodeMatch>();
        var i = exactStart && IndexOf(season, episode) is >= 0 and var typed ? typed : StartIndex(season, episode);
        if (i < 0) return Sequential(season, episode, lengths, this);
        foreach (var length in lengths)
        {
            var leadIn = result.All(r => r.Slot.IsSpecial);
            var isTyped = exactStart && result.Count == 0 && Slots[i].Season == season && Slots[i].Episode == episode;
            while (!isTyped && i < Slots.Count && Slots[i].IsSpecial
                   && (!TakesSpecial(i, length) || (leadIn && SpecialNumbers.IsTaken(Slots[i].Title, taken)))) i++;
            if (i >= Slots.Count)
            {
                var last = result.LastOrDefault()?.Slot ?? Slots[^1];
                var s = last.IsSpecial ? Slots.Where(x => !x.IsSpecial).Select(x => x.Season).DefaultIfEmpty(1).Last() : last.Season;
                var nextNumber = result.Where(r => r.Slot.Season == s).Select(r => r.Slot.End).DefaultIfEmpty(
                    Slots.Where(x => x.Season == s).Select(x => x.Episode).DefaultIfEmpty(0).Max()).Max() + 1;
                result.Add(new EpisodeMatch(new EpisodeSlot(s, nextNumber), length, LengthMatches: null));
                continue;
            }
            var slot = HoldsPair(i, length) ? EpisodeSlot.Join(Slots[i], Slots[i + 1]) : Slots[i];
            i += slot.End - slot.Episode + 1;
            result.Add(new EpisodeMatch(slot, length, slot.Runtime is null ? null : Fits(slot.Runtime, length)));
        }
        return result;
    }

    /// <summary>
    /// Lines a disc's episodes up with the guide again after some were corrected: each fixed row stays the
    /// episode it names, and the rows after it follow in airing order up to the next fixed one, by the same
    /// rules as <see cref="Assign"/>. The first row is where the disc starts. Titles come from the guide.
    /// </summary>
    /// <param name="taken">Season 00 numbers used by the library and other discs, not by this one.</param>
    public IReadOnlyList<EpisodeMatch> Realign(IReadOnlyList<EpisodeRow> rows, IReadOnlyList<TakenSpecial>? taken = null)
    {
        var result = new List<EpisodeMatch>();
        int? next = null; // where the next row carries on in the guide
        EpisodeSlot? unlisted = null; // or the episode before it, when the guide doesn't have that one
        // A disc that stores its episodes out of order: the other rows are those left between the fixed ones, then after them.
        var known = rows.Where(r => r.IsFixed && !r.Slot.IsSpecial).SelectMany(r => r.Slot.Parts()).Select(Find).Where(x => x >= 0).ToList();
        var shuffled = known.Zip(known.Skip(1)).Any(p => p.Second < p.First);
        var free = shuffled ? new Queue<int>(Enumerable.Range(known.Min(), Slots.Count - known.Min()).Where(x => !Slots[x].IsSpecial && !known.Contains(x))) : new Queue<int>();
        foreach (var row in rows)
        {
            int i;
            if (!row.IsFixed && free.TryDequeue(out var left)) (next, unlisted) = (left, null);
            if (row.IsFixed || (next is null && unlisted is null))
            {
                i = Find(row.Slot);
                // A disc numbered past a season's end starts the next season; a number typed by hand stays.
                if (i < 0 && !row.IsFixed && !row.Slot.IsSpecial)
                    i = SkipSpecials(StartIndex(row.Slot.Season, row.Slot.Episode), row.Length);
                if (i < 0 || i >= Slots.Count)
                {
                    result.Add(new EpisodeMatch(row.Slot with { Title = row.KeepTitle || row.Slot.IsSpecial ? row.Slot.Title : null, Runtime = null }, row.Length, null));
                    // A special the guide doesn't have says nothing about the episodes after it.
                    if (!row.Slot.IsSpecial) (next, unlisted) = (null, row.Slot);
                    continue;
                }
            }
            else
            {
                i = unlisted is null ? SkipSpecials(next!.Value, row.Length) : Slots.Count;
                if (i >= Slots.Count)
                {
                    var last = unlisted ?? result.Select(r => r.Slot).LastOrDefault(s => !s.IsSpecial) ?? Slots.LastOrDefault(s => !s.IsSpecial);
                    unlisted = new EpisodeSlot(last?.Season ?? 1, (last?.End ?? 0) + 1);
                    result.Add(new EpisodeMatch(Titled(unlisted, row), row.Length, null));
                    continue;
                }
            }
            var slot = Slots[i];
            var ending = row.IsFixed ? (row.Slot.IsDouble ? IndexOf(row.Slot.Season, row.Slot.End) : -1) : HoldsPair(i, row.Length) ? i + 1 : -1;
            if (ending > i) slot = EpisodeSlot.Join(slot, Slots[ending]);
            // Two numbers typed by hand stay, also when the guide doesn't have the second.
            else if (row.IsFixed && row.Slot.IsDouble) slot = slot with { LastEpisode = row.Slot.LastEpisode };
            result.Add(new EpisodeMatch(Titled(slot, row), row.Length, slot.Runtime is null ? null : Fits(slot.Runtime, row.Length)));
            (next, unlisted) = (Math.Max(i, ending) + 1, null);
        }

        // A special keeps the number it was given by hand; the others count up from those in use.
        var used = (taken ?? []).Concat(rows.Where(r => r.IsFixed && r.Slot.IsSpecial).Select(r => new TakenSpecial(r.Slot.Episode, r.Slot.Title)));
        return SpecialNumbers.Renumber(result, used);

        int SkipSpecials(int from, TimeSpan length)
        {
            var leadIn = result.All(r => r.Slot.IsSpecial);
            while (from >= 0 && from < Slots.Count && Slots[from].IsSpecial
                   && (!TakesSpecial(from, length) || (leadIn && SpecialNumbers.IsTaken(Slots[from].Title, taken)))) from++;
            return from;
        }

        static EpisodeSlot Titled(EpisodeSlot slot, EpisodeRow row) =>
            row.KeepTitle && !slot.IsSpecial && slot.Code == row.Slot.Code ? slot with { Title = row.Slot.Title } : slot;
    }

    /// <summary>A slot's place in the guide: specials by title, since their numbers here are the library's.</summary>
    private int Find(EpisodeSlot slot) => slot.IsSpecial
        ? Slots.ToList().FindIndex(s => Subtitles.EpisodeCheck.Same(s, slot))
        : IndexOf(slot.Season, slot.Episode);

    /// <summary>
    /// Where numbering from <paramref name="season"/> × <paramref name="episode"/> starts in airing order.
    /// The episode after a season's last one (S02E14 after S02E13) means the season is over: it starts
    /// right after S02E13, so a special and then S03E01 follow. Specials that aired just before the episode
    /// are included, since a disc may begin with one; each is only taken when a title fits its length.
    /// </summary>
    private int StartIndex(int season, int episode)
    {
        var i = IndexOf(season, episode);
        if (i < 0)
        {
            var previous = IndexOf(season, episode - 1);
            if (previous < 0 || Slots.Skip(previous + 1).Any(x => x.Season == season)) return -1;
            return previous + 1 < Slots.Count ? previous + 1 : -1;
        }
        while (i > 0 && Slots[i - 1].IsSpecial) i--;
        return i;
    }

    /// <summary>
    /// The regular episode after <paramref name="last"/> in airing order: S03E01 after S02E13, past any
    /// special between them. Null at the end of the guide, or for an episode it doesn't list.
    /// </summary>
    public (int Season, int Episode)? NextAfter(EpisodeSlot last)
    {
        var i = IndexOf(last.Season, last.End);
        if (i < 0) return null;
        var next = Slots.Skip(i + 1).FirstOrDefault(x => !x.IsSpecial);
        return next is null ? null : (next.Season, next.Episode);
    }

    /// <summary>Whether the guide lists this episode (a regular one, or a special it numbered).</summary>
    public bool Lists(EpisodeSlot slot) => IndexOf(slot.Season, slot.Episode) >= 0 && IndexOf(slot.Season, slot.End) >= 0;

    /// <summary>The length most regular episodes are listed with, to tell episodes from extras; null when none has one.</summary>
    public TimeSpan? UsualRuntime => Slots.Where(s => !s.IsSpecial && s.Runtime is not null).GroupBy(s => s.Runtime)
        .OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;

    /// <summary>
    /// Whether a title holds the episode at <paramref name="index"/> and the one after it: they are the two parts
    /// of one story, and it is too long for one. Runtimes are the broadcast slot, so 1:25 is two of 60 minutes.
    /// </summary>
    private bool HoldsPair(int index, TimeSpan length) =>
        index + 1 < Slots.Count && EpisodeSlot.ArePair(Slots[index], Slots[index + 1])
        && Slots[index].Runtime is { } runtime && length >= runtime * 1.3 && length <= runtime * 2.4;

    /// <summary>How many regular episodes the guide lists for a season.</summary>
    public int SeasonLength(int season) => Slots.Count(x => x.Season == season);

    /// <summary>Numbers titles one after another in one season, with titles from the guide when it has them.</summary>
    public static IReadOnlyList<EpisodeMatch> Sequential(int season, int episode, IReadOnlyList<TimeSpan> lengths, EpisodeGuide? guide = null) =>
        lengths.Select((length, k) =>
        {
            var known = guide?.Slots.FirstOrDefault(s => s.Season == season && s.Episode == episode + k);
            return new EpisodeMatch(known ?? new EpisodeSlot(season, episode + k), length,
                known?.Runtime is null ? null : Fits(known.Runtime, length));
        }).ToList();

    /// <summary>
    /// A special is taken for a title only on a close match (15%, at least 5 minutes either way), since
    /// a regular episode may come next instead: a 45-minute title is not the 60-minute special.
    /// A special without a runtime on TVmaze is never guessed; type it in.
    /// </summary>
    public static bool FitsSpecial(TimeSpan? runtime, TimeSpan length) =>
        runtime is { } r && Math.Abs((r - length).TotalMinutes) <= Math.Max(5, r.TotalMinutes * 0.15);

    /// <summary>
    /// Whether a title is the special at <paramref name="index"/> rather than the regular episode after it: it
    /// must be nearer the special's length. A special as long as a regular episode (The Infinite Quest, 45
    /// minutes, listed before S03E13) can't be told from it, and a season's discs hold the episode.
    /// </summary>
    private bool TakesSpecial(int index, TimeSpan length)
    {
        if (!FitsSpecial(Slots[index].Runtime, length)) return false;
        if (Slots.Skip(index).FirstOrDefault(s => !s.IsSpecial)?.Runtime is not { } regular) return true;
        return (Slots[index].Runtime!.Value - length).Duration() < (regular - length).Duration();
    }

    /// <summary>
    /// The special listed just before a regular episode that a title of this length could be as well, unless
    /// it is in <paramref name="taken"/>. Null when there is none.
    /// </summary>
    public EpisodeSlot? Lookalike(EpisodeSlot episode, TimeSpan length, IReadOnlyList<TakenSpecial>? taken = null)
    {
        if (episode.IsSpecial) return null;
        for (var i = IndexOf(episode.Season, episode.Episode) - 1; i >= 0 && Slots[i].IsSpecial; i--)
            if (FitsSpecial(Slots[i].Runtime, length) && !SpecialNumbers.IsTaken(Slots[i].Title, taken)) return Slots[i];
        return null;
    }

    /// <summary>
    /// TVmaze runtimes are the broadcast slot in minutes (45 for a 42-minute episode), so a title within
    /// 30% of it, or 8 minutes, counts as the same length.
    /// </summary>
    public static bool Fits(TimeSpan? runtime, TimeSpan length)
    {
        if (runtime is not { } r) return true;
        var diff = Math.Abs((r - length).TotalMinutes);
        return diff <= Math.Max(8, r.TotalMinutes * 0.3);
    }
}

/// <summary>One row of a disc to line up again (<see cref="EpisodeGuide.Realign"/>).</summary>
/// <param name="IsFixed">It is this episode for certain: numbered by hand, or confirmed by its subtitles.</param>
/// <param name="KeepTitle">Its title was typed by hand, so it stays while the number does.</param>
public sealed record EpisodeRow(EpisodeSlot Slot, TimeSpan Length, bool IsFixed = false, bool KeepTitle = false);

/// <summary>An episode given to one title, and whether the title's length agrees with TVmaze (null: unknown).</summary>
public sealed record EpisodeMatch(EpisodeSlot Slot, TimeSpan Length, bool? LengthMatches);
