using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using Rewind.Core.Library;

namespace Rewind.App.ViewModels;

/// <summary>A movie or series on the Library screen: a colored cover, and its files when chosen.</summary>
public sealed partial class LibraryTitleViewModel(LibraryTitle title, IReadOnlyList<LibraryItemViewModel> files) : ObservableObject
{
    // Cover and lettering colors. Every pair has at least 4.5:1 contrast.
    private static readonly (IBrush Cover, IBrush Text)[] Colors = new[]
    {
        ("#B8342C", "#FFFFFF"), ("#D9B45B", "#231A05"), ("#1F4E8C", "#FFFFFF"), ("#2E3D38", "#E9F2EC"),
        ("#4C6B2C", "#FFFFFF"), ("#E6DCCB", "#2A2119"), ("#7A4A2B", "#FFFFFF"), ("#58407A", "#FFFFFF"),
    }.Select(c => ((IBrush)new ImmutableSolidColorBrush(Color.Parse(c.Item1)), (IBrush)new ImmutableSolidColorBrush(Color.Parse(c.Item2)))).ToArray();

    // The same title always gets the same color (string.GetHashCode changes between runs).
    private readonly (IBrush Cover, IBrush Text) _colors = Colors[title.Name.Aggregate(7u, (h, c) => unchecked(h * 31 + c)) % (uint)Colors.Length];

    public LibraryTitle Title { get; } = title;
    public IReadOnlyList<LibraryItemViewModel> Files { get; } = files;
    public string Name => Title.Name;
    public string Year => Title.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    public string Heading => Title.Year is { } y ? $"{Name} ({y})" : Name;
    public string Kind => Title.IsShow ? "Show" : "Movie";
    public string SizeText => LibraryItemViewModel.FormatSize(Title.SizeBytes);
    public IBrush Cover => _colors.Cover;
    public IBrush CoverText => _colors.Text;

    /// <summary>"2 seasons · 27 episodes · 61.2 GB", or a movie's size.</summary>
    public string Facts
    {
        get
        {
            if (!Title.IsShow) return SizeText;
            var seasons = Title.Files.Where(f => f.Season > 0).Select(f => f.Season).Distinct().Count();
            return $"{seasons} season{(seasons == 1 ? "" : "s")} · {Title.EpisodeCount} episode{(Title.EpisodeCount == 1 ? "" : "s")} · {SizeText}";
        }
    }

    /// <summary>The files by season, then specials, then extras. A movie's files are one group.</summary>
    public IReadOnlyList<LibrarySeason> Seasons { get; } = GroupSeasons(title, files);

    private static IReadOnlyList<LibrarySeason> GroupSeasons(LibraryTitle title, IReadOnlyList<LibraryItemViewModel> files)
    {
        if (!title.IsShow) return [new LibrarySeason("Files", files)];
        var groups = files
            .GroupBy(f => f.Item.Kind == LibraryItemKind.Extra ? int.MaxValue : f.Item.Season is null or 0 ? int.MaxValue - 1 : f.Item.Season.Value)
            .OrderBy(g => g.Key).ToList();
        // "Season 1" while there is room for it, else "S1".
        var prefix = groups.Count > 3 ? "S" : "Season ";
        return groups.Select(g => new LibrarySeason(g.Key switch
        {
            int.MaxValue => "Extras",
            int.MaxValue - 1 => "Specials",
            var n => prefix + n.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }, g.ToList())).ToList();
    }

    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>One season of a series, or its specials or extras, in the panel beside the covers.</summary>
public sealed record LibrarySeason(string Label, IReadOnlyList<LibraryItemViewModel> Files);

/// <summary>One line of covers. The screen creates only the lines in view, so a big library stays quick.</summary>
public sealed record LibraryRow(IReadOnlyList<LibraryTitleViewModel> Titles, int Columns);
