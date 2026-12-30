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

    /// <summary>The share of the words read from the disc that known subtitles have too, 0 to 1: how well they were read.</summary>
    public double Quality { get; init; }

    /// <summary>The scores of the episodes it was compared with, best first, for the log.</summary>
    public string? Detail { get; init; }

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
        if (!a.IsSpecial) return a.Season == b.Season && a.Episode == b.Episode && a.End == b.End;
        static string Squash(string? s) => s is null ? "" : string.Concat(s.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        return Squash(a.Title) is { Length: > 0 } title && title == Squash(b.Title);
    }
}

/// <summary>One file read from the disc and the episode names suggested for it (several when it is to be split).</summary>
public sealed record EpisodeFile(string Path, IReadOnlyList<EpisodeSlot> Slots)
{
    /// <summary>One title so long that it may hold two episodes: its halves are compared apart.</summary>
    public bool MayHoldTwo { get; init; }
}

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

    /// <param name="slot">The episode, or two of them, that this file or part of a file is named.</param>
    private sealed class Item(EpisodeSlot slot)
    {
        public EpisodeSlot Slot { get; } = slot;

        /// <summary>The three-word runs of its dialogue, for each half apart when it may hold two episodes.</summary>
        public List<HashSet<string>> Halves { get; } = [];
        public List<string> Words { get; } = [];
        public string? Note { get; set; }

        /// <summary>The share of the words that occur in any of the known subtitles: about 0.9 when read well, half when read badly.</summary>
        public double Quality { get; set; } = 1;

        /// <summary>For each episode compared, how much of each half is in it.</summary>
        public List<(EpisodeSlot Slot, double[] Scores)> Scores { get; } = [];

        public bool IsRead => Halves.Count > 0;

        public bool OwnCompared => Slot.Parts().All(p => Scores.Any(s => EpisodeCheck.Same(s.Slot, p)));

        public void Compare(Known k)
        {
            if (IsRead) Scores.Add((k.Slot, Halves.Select(h => DialogueMatcher.Score(h, k.Runs)).ToArray()));
        }

        /// <summary>
        /// The episode that clearly scores best, if any does. A title in two halves is two episodes when each half
        /// is one of them; when only one half is known, that says nothing for certain.
        /// </summary>
        public (EpisodeSlot Slot, double Score)? Match()
        {
            if (Scores.Count == 0) return null;
            if (Halves.Count == 1) return Best(0);
            var (a, b) = (Best(0), Best(1));
            if (a is not { } first || b is not { } second) return null;
            var score = (first.Score + second.Score) / 2;
            bool InSlot(EpisodeSlot s) => Slot.IsDouble && Slot.Parts().Any(p => EpisodeCheck.Same(p, s));
            // The known subtitles of one part may hold both, so for a two-parter it is enough that nothing else fits.
            if (InSlot(first.Slot) && InSlot(second.Slot)) return (Slot, score);
            if (EpisodeCheck.Same(first.Slot, second.Slot)) return (first.Slot, score);
            return !first.Slot.IsSpecial && first.Slot.Season == second.Slot.Season && second.Slot.Episode == first.Slot.Episode + 1
                ? (EpisodeSlot.Join(first.Slot, second.Slot), score) : null;
        }

        /// <summary>Halves that are different episodes, or of which only one is known.</summary>
        public bool IsHalfKnown => Halves.Count == 2 && Match() is null && (Best(0) ?? Best(1)) is not null;

        public EpisodeSlot? KnownHalf => (Best(0) ?? Best(1))?.Slot;

        private (EpisodeSlot Slot, double Score)? Best(int half)
        {
            var best = Scores.MaxBy(s => s.Scores[half]);
            var others = Scores.Where(s => !EpisodeCheck.Same(s.Slot, best.Slot)
                                           // The two parts of one story may both hold the other's words ("Previously on…").
                                           && !(Slot.IsDouble && Slot.Parts().Any(p => EpisodeCheck.Same(p, s.Slot)) && Slot.Parts().Any(p => EpisodeCheck.Same(p, best.Slot)))).ToList();
            var next = others.Select(s => s.Scores[half]).DefaultIfEmpty(0).Max();
            return DialogueMatcher.IsMatch(best.Scores[half], next, others.Count, Quality) ? (best.Slot, best.Scores[half]) : null;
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
            var halves = parts.Count == 1 && (file.MayHoldTwo || parts[0].Slot.IsDouble) ? 2 : 1;
            var dialogue = await reader.ReadAsync(file.Path, parts.Count * halves, cancellationToken).ConfigureAwait(false);
            for (var i = 0; i < parts.Count; i++)
            {
                var spoken = dialogue.Parts.Skip(i * halves).Take(halves).ToList();
                if (spoken.Count < halves) parts[i].Note = dialogue.Problem ?? "Its subtitles couldn't be read.";
                else if (spoken.All(p => DialogueMatcher.RunsWithin(p).Count >= DialogueMatcher.FewestRuns && DialogueMatcher.IsEnglishDialogue(p)))
                {
                    parts[i].Halves.AddRange(spoken.Select(DialogueMatcher.RunsWithin));
                    parts[i].Words.AddRange(spoken.SelectMany(p => p).SelectMany(DialogueMatcher.Words));
                }
                else parts[i].Note = "Too little of its subtitles could be read to check.";
            }
            items.AddRange(parts);
        }

        var fetched = new List<EpisodeSlot>();
        var vocabulary = new HashSet<string>(StringComparer.Ordinal);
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
            vocabulary.UnionWith(cues.SelectMany(DialogueMatcher.Words));
            foreach (var item in items)
            {
                item.Compare(k);
                item.Quality = DialogueMatcher.ShareKnown(item.Words, vocabulary);
            }
            return true;
        }
        bool Fetched(EpisodeSlot slot) => fetched.Any(f => EpisodeCheck.Same(f, slot));

        if (items.Any(i => i.IsRead))
        {
            foreach (var part in items.SelectMany(i => i.Slot.Parts()))
                if (!Fetched(part)) await FetchAsync(part).ConfigureAwait(false);

            // Compared with its own episode and not it: look at the episodes around it, nearest first.
            bool Open(Item i) => i.IsRead && i.Match() is null && i.OwnCompared;
            var extra = 0;
            for (var distance = 1; guide is not null && distance <= MostExtra && extra < MostExtra && stopped is null; distance++)
            {
                foreach (var item in items.Where(Open).ToList())
                {
                    var parts = item.Slot.Parts();
                    var at = guide.Slots.ToList().FindIndex(s => EpisodeCheck.Same(s, parts[0]));
                    if (at < 0) continue;
                    foreach (var near in new[] { at + parts.Count - 1 + distance, at - distance })
                    {
                        if (near < 0 || near >= guide.Slots.Count || extra >= MostExtra || !Open(item) || Fetched(guide.Slots[near])) continue;
                        extra++;
                        await FetchAsync(guide.Slots[near]).ConfigureAwait(false);
                    }
                }
            }
            // Still nothing: the known subtitles may have been filed under the wrong episode. Try another upload.
            foreach (var item in items.Where(Open).ToList())
                foreach (var part in item.Slot.Parts())
                    if (Open(item)) await FetchAsync(part, version: 1).ConfigureAwait(false);
        }

        return items.Select(item =>
        {
            if (!item.IsRead) return new EpisodeCheck { Note = item.Note };
            var check = new EpisodeCheck
            {
                Quality = Math.Round(item.Quality, 2),
                Detail = string.Join(", ", item.Scores.OrderByDescending(s => s.Scores.Max()).Take(3)
                    .Select(s => $"{s.Slot.Code} {string.Join("/", s.Scores.Select(x => x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)))}")),
            };
            if (item.Match() is { } m) return check with { Match = m.Slot, Score = Math.Round(m.Score, 3) };
            if (item.IsHalfKnown)
                return check with { Note = $"Only half of this title matches {item.KnownHalf!.Code}. It may hold two episodes: then type both numbers, such as {item.KnownHalf.Episode}-{item.KnownHalf.Episode + 1}." };
            if (item.OwnCompared && item.Quality < DialogueMatcher.ReadableShare)
                return check with { Note = $"Its subtitles were read too poorly to tell ({item.Quality:P0} of the words are known)." };
            return check with
            {
                NotThese = item.Scores.Select(s => s.Slot).Concat(item.OwnCompared ? [item.Slot] : []).Distinct().ToList(),
                Note = item.OwnCompared ? null
                    : stopped ?? $"OpenSubtitles has no usable English subtitles for {item.Slot.Code} to compare with.",
            };
        }).ToList();
    }
}
