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

    /// <summary>Several files (episodes, extras) are listed to choose from; a lone movie file is not.</summary>
    public bool HasSeveralFiles => Files.Count > 1;

    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>One line of covers. The screen creates only the lines in view, so a big library stays quick.</summary>
public sealed record LibraryRow(IReadOnlyList<LibraryTitleViewModel> Titles, int Columns);
