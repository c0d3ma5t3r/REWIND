using CommunityToolkit.Mvvm.ComponentModel;
using Rewind.Core.Discs;
using Rewind.Core.Storage;

namespace Rewind.App.ViewModels;

/// <summary>One title on the disc, with whether it is checked for ripping.</summary>
public sealed partial class TitleRowViewModel(TitleInfo title, bool isMain, bool isShort) : ObservableObject
{
    public TitleInfo Title { get; } = title;
    public bool IsMain { get; } = isMain;
    public bool IsShort { get; } = isShort;

    [ObservableProperty]
    public partial bool IsChecked { get; set; } = isMain;

    public int Id => Title.Id;
    public string Number => Title.Id.ToString("00");
    public string Length => Title.Duration.ToString(@"h\:mm\:ss");
    public string Size => FreeSpace.Format(Title.SizeBytes);
    public string Chapters => Title.Chapters.ToString();
    public string Summary => $"{Length} · {Size}";
    public string Source => Title.SourceFileName ?? string.Empty;
}

/// <summary>An audio or subtitle track and whether the language preferences keep it.</summary>
public sealed record TrackRow(string Label, bool Kept)
{
    public string Mark => Kept ? "Kept" : "Skipped";
}
