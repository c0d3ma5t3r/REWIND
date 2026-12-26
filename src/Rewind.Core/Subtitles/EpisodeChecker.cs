using Rewind.Core.Metadata;
using Rewind.Core.Naming;

namespace Rewind.Core.Subtitles;

public enum EpisodeCheckState
{
    /// <summary>Not compared: no subtitles on the disc or none known, or OpenSubtitles couldn't be reached.</summary>
    Unknown,

    /// <summary>The dialogue is this episode's.</summary>
    Confirmed,

    /// <summary>The dialogue was compared and is not this episode's.</summary>
    Mismatch,
}

/// <summary>
/// What the dialogue of one episode file says, whatever the file is named: the episode it matches, and
/// those it was compared with and doesn't. A name typed later is judged by the same result.
/// </summary>
public sealed record EpisodeCheck
{
    public EpisodeSlot? Match { get; init; }

    /// <summary>The share of the dialogue found in the matching episode's subtitles.</summary>
    public double Score { get; init; }

    public IReadOnlyList<EpisodeSlot> NotThese { get; init; } = [];

    /// <summary>Why it could not be compared.</summary>
    public string? Note { get; init; }

    public EpisodeCheckState StateFor(EpisodeSlot? slot)
    {
        if (slot is null) return EpisodeCheckState.Unknown;
        if (Match is not null) return Same(Match, slot) ? EpisodeCheckState.Confirmed : EpisodeCheckState.Mismatch;
        return NotThese.Any(n => Same(n, slot)) ? EpisodeCheckState.Mismatch : EpisodeCheckState.Unknown;
    }

    /// <summary>Specials are the same by title, since their numbers differ between TVmaze and the library.</summary>
    public static bool Same(EpisodeSlot a, EpisodeSlot b)
    {
        if (a.IsSpecial != b.IsSpecial) return false;
        if (!a.IsSpecial) return a.Season == b.Season && a.Episode == b.Episode;
        static string Squash(string? s) => s is null ? "" : string.Concat(s.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        return Squash(a.Title) is { Length: > 0 } title && title == Squash(b.Title);
    }
}

/// <summary>One file read from the disc and the episode names suggested for it (several when it is to be split).</summary>
public sealed record EpisodeFile(string Path, IReadOnlyList<EpisodeSlot> Slots);

/// <summary>
/// Checks which episodes a disc's files are by comparing their English subtitles with known ones. Each file
/// is compared with the episodes suggested for the whole disc, and, if none fits, with those that air
/// around it, few enough to leave most of the day's downloads for other discs.
/// </summary>
public sealed class EpisodeChecker(IDiscSubtitleReader reader, IKnownSubtitles known)
{
    /// <summary>Most subtitles downloaded for one disc beyond those of its suggested episodes.</summary>
    public const int MostExtra = 6;

    private sealed record Known(EpisodeSlot Slot, HashSet<string> Runs);

    private sealed class Item(EpisodeSlot slot)
    {
        public EpisodeSlot Slot { get; } = slot;
        public HashSet<string>? Runs { get; set; }
        public string? Note { get; set; }
        public List<(EpisodeSlot Slot, double Score)> Scores { get; } = [];

        public void Compare(Known k)
        {
            if (Runs is not null) Scores.Add((k.Slot, DialogueMatcher.Score(Runs, k.Runs)));
        }

        /// <summary>The episode that clearly scores best, if any does.</summary>
        public (EpisodeSlot Slot, double Score)? Match()
        {
            if (Scores.Count == 0) return null;
            var best = Scores.MaxBy(s => s.Score);
            var next = Scores.Where(s => !EpisodeCheck.Same(s.Slot, best.Slot)).Select(s => s.Score).DefaultIfEmpty(0).Max();
            return best.Score >= DialogueMatcher.SameEpisode && best.Score >= next * DialogueMatcher.Lead ? best : null;
        }
    }

    /// <summary>One result per suggested episode, in order. Problems are in the results' notes, never thrown.</summary>
    public async Task<IReadOnlyList<EpisodeCheck>> CheckAsync(SeriesName series, EpisodeGuide? guide, IReadOnlyList<EpisodeFile> files,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var items = new List<Item>();
        foreach (var file in files)
        {
            progress?.Report($"Reading subtitles, title {items.Count + 1}");
            var parts = file.Slots.Select(s => new Item(s)).ToList();
            var dialogue = await reader.ReadAsync(file.Path, parts.Count, cancellationToken).ConfigureAwait(false);
            for (var i = 0; i < parts.Count; i++)
            {
                if (i >= dialogue.Parts.Count) parts[i].Note = dialogue.Problem ?? "Its subtitles couldn't be read.";
                else if (DialogueMatcher.RunsWithin(dialogue.Parts[i]) is var runs && runs.Count >= DialogueMatcher.FewestRuns && DialogueMatcher.IsEnglishDialogue(dialogue.Parts[i]))
                    parts[i].Runs = runs;
                else parts[i].Note = "Too little of its subtitles could be read to check.";
            }
            items.AddRange(parts);
        }

        var fetched = new List<EpisodeSlot>();
        string? stopped = null;
        async Task<bool> FetchAsync(EpisodeSlot slot, int version = 0)
        {
            if (stopped is not null) return false;
            fetched.Add(slot);
            progress?.Report($"Comparing with {slot.Code}");
            string? text;
            try { text = await known.GetAsync(series, slot, version, cancellationToken).ConfigureAwait(false); }
            catch (SubtitleSourceException ex)
            {
                stopped = ex.Message;
                return false;
            }
            if (text is null) return false;
            var cues = SrtFile.Parse(text).Select(c => c.Text).ToList();
            if (cues.Count < 40 || !DialogueMatcher.IsEnglishDialogue(cues)) return false;
            var k = new Known(slot, DialogueMatcher.RunsAcross(cues));
            foreach (var item in items) item.Compare(k);
            return true;
        }
        bool Fetched(EpisodeSlot slot) => fetched.Any(f => EpisodeCheck.Same(f, slot));

        if (items.Any(i => i.Runs is not null))
        {
            foreach (var item in items)
                if (!Fetched(item.Slot)) await FetchAsync(item.Slot).ConfigureAwait(false);

            // Compared with its own episode and not it: look at the episodes around it, nearest first.
            bool Open(Item i) => i.Runs is not null && i.Match() is null && i.Scores.Any(s => EpisodeCheck.Same(s.Slot, i.Slot));
            var extra = 0;
            for (var distance = 1; guide is not null && distance <= MostExtra && extra < MostExtra && stopped is null; distance++)
            {
                foreach (var item in items.Where(Open).ToList())
                {
                    var at = guide.Slots.ToList().FindIndex(s => EpisodeCheck.Same(s, item.Slot));
                    if (at < 0) continue;
                    foreach (var near in new[] { at + distance, at - distance })
                    {
                        if (near < 0 || near >= guide.Slots.Count || extra >= MostExtra || !Open(item) || Fetched(guide.Slots[near])) continue;
                        extra++;
                        await FetchAsync(guide.Slots[near]).ConfigureAwait(false);
                    }
                }
            }
            // Still nothing: the known subtitles may have been filed under the wrong episode. Try another upload.
            foreach (var item in items.Where(Open).ToList())
                if (Open(item)) await FetchAsync(item.Slot, version: 1).ConfigureAwait(false);
        }

        return items.Select(item =>
        {
            if (item.Match() is { } m) return new EpisodeCheck { Match = m.Slot, Score = Math.Round(m.Score, 3) };
            if (item.Runs is null) return new EpisodeCheck { Note = item.Note };
            return new EpisodeCheck
            {
                NotThese = item.Scores.Select(s => s.Slot).Distinct().ToList(),
                Note = item.Scores.Any(s => EpisodeCheck.Same(s.Slot, item.Slot)) ? null
                    : stopped ?? $"OpenSubtitles has no usable English subtitles for {item.Slot.Code} to compare with.",
            };
        }).ToList();
    }
}
