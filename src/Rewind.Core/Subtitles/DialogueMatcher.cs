using System.Text;
using System.Text.RegularExpressions;

namespace Rewind.Core.Subtitles;

/// <summary>
/// Compares a disc's dialogue with an episode's known subtitles by the three-word runs they share. That
/// needs no matching times (PAL discs run 4% fast) and survives text recognition's odd wrong letter, while
/// two different episodes share only everyday phrases ("I don't know").
/// </summary>
public static partial class DialogueMatcher
{
    /// <summary>At least this share of the disc's runs in the known subtitles: the same episode.</summary>
    public const double SameEpisode = 0.2;

    /// <summary>The runner-up must also be this many times lower.</summary>
    public const double Lead = 2;

    /// <summary>
    /// Text recognition spoils a run when it misreads any of its three words, so badly read subtitles score far
    /// lower for the right episode too: with half the words wrong, about 0.1. They are then judged by this, and
    /// only against at least two other episodes that score <see cref="PoorLead"/> times lower. Different episodes
    /// share up to about 0.05, and less when badly read.
    /// </summary>
    public const double PoorSameEpisode = 0.08;
    public const double PoorLead = 4;

    /// <summary>The share of words that known subtitles have too when the disc's were read well.</summary>
    public const double WellReadShare = 0.85;

    /// <summary>Below this share, not matching an episode says nothing.</summary>
    public const double ReadableShare = 0.5;

    /// <summary>Whether a score says it is the same episode, with the next best score, how many others were compared, and how well it was read.</summary>
    public static bool IsMatch(double score, double next, int others, double quality)
    {
        if (score >= SameEpisode) return score >= next * Lead;
        var expected = SameEpisode * Math.Pow(Math.Min(1, quality / WellReadShare), 3);
        return others >= 2 && score >= Math.Max(PoorSameEpisode, expected) && score >= next * PoorLead;
    }

    /// <summary>The share of a disc's words, but for the shortest, that occur in known subtitles.</summary>
    public static double ShareKnown(IEnumerable<string> words, HashSet<string> known)
    {
        var longer = words.Where(w => w.Length >= 3).ToList();
        return longer.Count == 0 ? 0 : (double)longer.Count(known.Contains) / longer.Count;
    }

    /// <summary>Fewer runs than this can't tell episodes apart.</summary>
    public const int FewestRuns = 80;

    private static readonly HashSet<string> Everyday = Words(
        "the a an and or but to of in on at it is was be are am i you he she we they me him her us them my your his our this that "
        + "what who where when why how no not yes do did don't can can't will have has had there here for with from all just know get got go oh so if").ToHashSet();

    /// <summary>The distinct three-word runs of subtitles sampled from a disc: within each subtitle only, as its neighbors may be missing.</summary>
    public static HashSet<string> RunsWithin(IEnumerable<string> cues)
    {
        var runs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cue in cues) AddRuns(Words(cue), runs);
        return runs;
    }

    /// <summary>The three-word runs of complete subtitles, also across two subtitles, since line breaks differ between versions.</summary>
    public static HashSet<string> RunsAcross(IEnumerable<string> cues)
    {
        var runs = new HashSet<string>(StringComparer.Ordinal);
        AddRuns(cues.SelectMany(Words).ToList(), runs);
        return runs;
    }

    private static void AddRuns(List<string> words, HashSet<string> runs)
    {
        for (var i = 0; i + 2 < words.Count; i++) runs.Add($"{words[i]} {words[i + 1]} {words[i + 2]}");
    }

    /// <summary>The share of the disc's runs that the known subtitles have, 0 to 1.</summary>
    public static double Score(HashSet<string> disc, HashSet<string> known) =>
        disc.Count == 0 ? 0 : (double)disc.Count(known.Contains) / disc.Count;

    /// <summary>
    /// Whether text reads as English dialogue: enough of it, with the usual share of everyday words. Failed
    /// text recognition and other languages have few, and must not count as "another episode".
    /// </summary>
    public static bool IsEnglishDialogue(IEnumerable<string> cues)
    {
        var words = cues.SelectMany(Words).ToList();
        return words.Count >= 100 && words.Count(Everyday.Contains) >= words.Count * 0.2;
    }

    /// <summary>
    /// Plain lower-case words, without markup, sound descriptions or speaker names. Letters that text
    /// recognition mixes up (l, 1, | and I; 0 and O) are made the same.
    /// </summary>
    public static List<string> Words(string text)
    {
        text = NotSpoken().Replace(text, " ");
        text = Speaker().Replace(text, " ");
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var c in text + " ")
        {
            if (c is '\'' or '’' or '‘' or '`') continue;
            if (char.IsLetterOrDigit(c) || c == '|')
            {
                word.Append(char.ToLowerInvariant(c) switch { 'l' or '1' or '|' => 'i', '0' => 'o', var other => other });
            }
            else if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }
        return words;
    }

    /// <summary>Tags such as &lt;i&gt; and {\an8}, and [door slams] or (SIGHS).</summary>
    [GeneratedRegex(@"<[^>]*>|\{[^}]*\}|\[[^\]]*\]|\([^)]*\)")]
    private static partial Regex NotSpoken();

    /// <summary>"DOCTOR: Run!" at the start of a line.</summary>
    [GeneratedRegex(@"^[-\s]*[A-Z][A-Z0-9 .'&-]{1,24}:", RegexOptions.Multiline)]
    private static partial Regex Speaker();
}
