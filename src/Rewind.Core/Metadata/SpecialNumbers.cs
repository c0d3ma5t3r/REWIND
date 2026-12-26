using System.Globalization;
using System.Text.RegularExpressions;
using Rewind.Core.Naming;

namespace Rewind.Core.Metadata;

/// <summary>A Season 00 number already used in the library or by a disc on its way there, and its title if known.</summary>
public sealed record TakenSpecial(int Number, string? Title);

/// <summary>
/// Numbers specials in the order they reach the library, as Clark asked (Dec 23): TVmaze lists every
/// special, including 2-minute prequels and minisodes that a box set doesn't have, so its numbering ran
/// to 19 by series 6 where the box set has 10. A special already saved under its title keeps its number;
/// a new one takes the number after the highest in use.
/// </summary>
public static partial class SpecialNumbers
{
    /// <summary>The disc's matches with each special that has a title numbered as above.</summary>
    public static IReadOnlyList<EpisodeMatch> Renumber(IReadOnlyList<EpisodeMatch> matches, IEnumerable<TakenSpecial> taken)
    {
        if (!matches.Any(m => m.Slot.IsSpecial)) return matches;
        var used = taken.ToList();
        var result = new List<EpisodeMatch>(matches.Count);
        foreach (var m in matches)
        {
            if (!m.Slot.IsSpecial || string.IsNullOrWhiteSpace(m.Slot.Title))
            {
                result.Add(m);
                continue;
            }
            var number = NumberOf(m.Slot.Title, used) ?? used.Select(u => u.Number).DefaultIfEmpty(0).Max() + 1;
            used.Add(new TakenSpecial(number, m.Slot.Title));
            result.Add(m with { Slot = m.Slot with { Episode = number } });
        }
        return result;
    }

    /// <summary>
    /// The Season 00 numbers in a show's folders, read from file names: "TheChristmasInvasionS00E01.mkv"
    /// or "Doctor Who S00E01 The Christmas Invasion.mkv". Folders that don't exist are skipped.
    /// </summary>
    public static IReadOnlyList<TakenSpecial> InFolders(params string?[] seasonZeroFolders)
    {
        var taken = new List<TakenSpecial>();
        foreach (var folder in seasonZeroFolders)
        {
            if (string.IsNullOrEmpty(folder)) continue;
            try
            {
                if (!Directory.Exists(folder)) continue;
                taken.AddRange(Directory.EnumerateFiles(folder, "*.mkv").Select(FromPath).OfType<TakenSpecial>());
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return taken;
    }

    /// <summary>The special a planned or saved file is, or null for a file that isn't S00Exx.</summary>
    public static TakenSpecial? FromPath(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var match = Code().Match(name);
        if (!match.Success) return null;
        var rest = name.Remove(match.Index, match.Length);
        return new TakenSpecial(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), rest);
    }

    /// <summary>The Season 00 folder of a show in a library root.</summary>
    public static string FolderOf(string root, SeriesName series) =>
        Path.Combine(root, JellyfinNamer.SeriesFolderName(series), JellyfinNamer.SeasonFolder(0));

    /// <summary>Whether a special with this title is already in the library or on its way there.</summary>
    public static bool IsTaken(string? title, IReadOnlyList<TakenSpecial>? taken) =>
        title is not null && taken is not null && NumberOf(title, taken) is not null;

    private static int? NumberOf(string title, IEnumerable<TakenSpecial> used)
    {
        var compact = Squash(title);
        if (compact.Length == 0) return null;
        // A file name may start with the series ("Doctor Who S00E01 The Christmas Invasion"): the title ends it.
        return used.Where(u => Squash(u.Title) is { Length: > 0 } t && t.EndsWith(compact, StringComparison.OrdinalIgnoreCase))
            .Select(u => (int?)u.Number).FirstOrDefault();
    }

    private static string Squash(string? text) =>
        string.IsNullOrEmpty(text) ? string.Empty : string.Concat(text.Where(char.IsLetterOrDigit));

    [GeneratedRegex(@"S00E(\d{1,3})", RegexOptions.IgnoreCase)]
    private static partial Regex Code();
}
