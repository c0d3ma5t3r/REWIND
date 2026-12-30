using System.Globalization;
using System.Text.RegularExpressions;
using Rewind.Core.Ripping;

namespace Rewind.Core.Library;

public enum LibraryItemKind
{
    Movie,
    Episode,
    Extra,
}

/// <summary>One video file in the Movies or Shows folder, recognised from its Jellyfin path.</summary>
public sealed record LibraryItem(
    string Path,
    LibraryItemKind Kind,
    string Title,
    int? Year,
    /// <summary>The series name, for episodes and show extras.</summary>
    string? Series,
    int? Season,
    int? Episode,
    string? ExtraFolder,
    long SizeBytes,
    DateTime ModifiedUtc)
{
    /// <summary>"Movie (2010)", "Series S01E02", or "Movie (2010) · extras · Title 03".</summary>
    public string DisplayName => Kind switch
    {
        LibraryItemKind.Episode when Season is { } s && Episode is { } e =>
            string.Create(CultureInfo.InvariantCulture, $"{Series} S{s:00}E{e:00}") + EndCode,
        LibraryItemKind.Extra => $"{Group} · {ExtraFolder} · {Title}",
        _ => Year is { } y ? string.Create(CultureInfo.InvariantCulture, $"{Title} ({y})") : Title,
    };

    /// <summary>
    /// The episode's own name, from "RoseS01E01" or "Doctor Who S01E01 Rose"; null when the file name has none.
    /// </summary>
    /// <summary>The second episode when the file holds two.</summary>
    public int? LastEpisode { get; init; }

    /// <summary>"-E26" for a file that holds two episodes, otherwise empty.</summary>
    public string EndCode => LastEpisode is { } last ? string.Create(CultureInfo.InvariantCulture, $"-E{last:00}") : "";

    public string? EpisodeName => Kind == LibraryItemKind.Episode ? LibraryScanner.EpisodeNameOf(Title, Series) : null;

    /// <summary>The movie or series folder the file belongs to ("Inception (2010)"), for grouping.</summary>
    public string Group { get; init; } = Title;

    /// <summary>True for files under the Shows folder.</summary>
    public bool IsShow { get; init; }
}

/// <summary>
/// Lists the video files under the library roots and works out what each one is from the folder
/// layout REWIND writes (and Jellyfin reads): Movie (Year)/Movie (Year).mkv, extras subfolders, and
/// Series (Year)/Season NN/Series SNNEMM.mkv. Half-written rips in .rewind-partial are skipped.
/// </summary>
public static partial class LibraryScanner
{
    private static readonly string[] VideoExtensions = [".mkv", ".mp4", ".m4v", ".avi", ".ts", ".m2ts"];

    private static readonly HashSet<string> ExtraFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "extras", "featurettes", "behind the scenes", "deleted scenes", "interviews", "scenes", "shorts", "trailers", "specials",
    };

    public static IReadOnlyList<LibraryItem> Scan(string moviesRoot, string showsRoot, CancellationToken cancellationToken = default)
    {
        var items = new List<LibraryItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (root, shows) in new[] { (showsRoot, true), (moviesRoot, false) })
        {
            foreach (var file in Files(root, cancellationToken))
            {
                if (!seen.Add(file)) continue;
                var info = new FileInfo(file);
                items.Add(Recognise(root, file, shows, info.Length, info.LastWriteTimeUtc));
            }
        }
        return items
            .OrderBy(i => i.IsShow ? 1 : 0)
            .ThenBy(i => i.Group, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Kind == LibraryItemKind.Extra ? 1 : 0)
            .ThenBy(i => i.Season).ThenBy(i => i.Episode)
            .ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static IEnumerable<string> Files(string root, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) yield break;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            string[] subdirs, files;
            try
            {
                subdirs = Directory.GetDirectories(dir);
                files = Directory.GetFiles(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var d in subdirs)
                if (System.IO.Path.GetFileName(d) is { } name && name != RipQueue.PartialFolderName && !name.StartsWith('.'))
                    pending.Push(d);
            foreach (var f in files)
                if (VideoExtensions.Contains(System.IO.Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                    yield return f;
        }
    }

    internal static LibraryItem Recognise(string root, string file, bool showsRoot, long size, DateTime modified)
    {
        var rel = System.IO.Path.GetRelativePath(root, file).Split(System.IO.Path.DirectorySeparatorChar);
        var name = System.IO.Path.GetFileNameWithoutExtension(file);
        var top = rel.Length > 1 ? rel[0] : null;
        var (topTitle, topYear) = SplitYear(top ?? name);
        var group = top ?? name;

        var episode = EpisodeRegex().Match(name);
        if (showsRoot || episode.Success)
        {
            if (episode.Success)
            {
                return new LibraryItem(file, LibraryItemKind.Episode, name, topYear, topTitle,
                    int.Parse(episode.Groups["s"].Value, CultureInfo.InvariantCulture),
                    int.Parse(episode.Groups["e"].Value, CultureInfo.InvariantCulture), null, size, modified)
                    { Group = group, IsShow = true, LastEpisode = episode.Groups["last"] is { Success: true } last ? int.Parse(last.Value, CultureInfo.InvariantCulture) : null };
            }
            var extraFolder = rel.Length > 2 ? rel[^2] : null;
            return new LibraryItem(file, LibraryItemKind.Extra, name, topYear, topTitle, null, null,
                extraFolder ?? "extras", size, modified) { Group = group, IsShow = true };
        }

        // Movies/<Movie (Year)>/<extras folder>/<name>.mkv
        if (rel.Length > 2 && ExtraFolders.Contains(rel[^2]))
            return new LibraryItem(file, LibraryItemKind.Extra, name, topYear, null, null, null, rel[^2].ToLowerInvariant(), size, modified)
                { Group = group };

        var (title, year) = SplitYear(name);
        if (top is null) group = year is { } y ? string.Create(CultureInfo.InvariantCulture, $"{title} ({y})") : title;
        return new LibraryItem(file, LibraryItemKind.Movie, title, year ?? topYear, null, null, null, null, size, modified)
            { Group = group };
    }

    internal static string? EpisodeNameOf(string fileName, string? series)
    {
        var code = EpisodeRegex().Match(fileName);
        if (!code.Success) return null;
        char[] edges = [' ', '-', '.', '_'];
        var after = fileName[(code.Index + code.Length)..].Trim(edges);
        var before = SplitYear(fileName[..code.Index]).Title.Trim(edges);
        return after.Length > 0 ? after
            : before.Length > 0 && !before.Equals(series, StringComparison.OrdinalIgnoreCase) ? before
            : null;
    }

    /// <summary>"Movie (2010)" → ("Movie", 2010); also drops a trailing " [imdbid-…]" or " - Edition".</summary>
    internal static (string Title, int? Year) SplitYear(string name)
    {
        var clean = IdRegex().Replace(name, string.Empty).Trim();
        var m = YearRegex().Match(clean);
        return m.Success
            ? (clean[..m.Index].Trim(), int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
            : (clean, null);
    }

    // "Firefly S01E02" in any case, and REWIND's own "RoseS01E01", where the code follows the title directly.
    [GeneratedRegex(@"(?:\b[Ss](?<s>\d{1,2})[Ee](?<e>\d{1,3})|S(?<s>\d{2})E(?<e>\d{2,3}))(?:-[Ee](?<last>\d{1,3})(?!\d))?")]
    private static partial Regex EpisodeRegex();

    [GeneratedRegex(@"\s*\((\d{4})\)")]
    private static partial Regex YearRegex();

    [GeneratedRegex(@"\s*\[[^\]]*\]")]
    private static partial Regex IdRegex();
}
