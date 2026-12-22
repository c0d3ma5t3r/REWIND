namespace Rewind.Core.Library;

/// <summary>One movie or series in the library: a cover on the Library screen, with its files.</summary>
public sealed record LibraryTitle(string Name, int? Year, bool IsShow, IReadOnlyList<LibraryItem> Files)
{
    public long SizeBytes => Files.Sum(f => f.SizeBytes);

    public int EpisodeCount => Files.Count(f => f.Kind == LibraryItemKind.Episode);

    /// <summary>
    /// Puts files in the same movie or series folder together, keeping the order of
    /// <see cref="LibraryScanner.Scan"/>: the movie (or episodes in order) first, then extras.
    /// </summary>
    public static IReadOnlyList<LibraryTitle> Group(IEnumerable<LibraryItem> items) =>
        items.GroupBy(i => (i.IsShow, i.Group))
            .Select(g =>
            {
                var (name, year) = LibraryScanner.SplitYear(g.Key.Group);
                return new LibraryTitle(name, year, g.Key.IsShow, g.ToList());
            })
            .ToList();
}
