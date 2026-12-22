using CommunityToolkit.Mvvm.ComponentModel;

namespace Rewind.App.ViewModels;

/// <summary>One episode on the Rip screen: its code and an editable title.</summary>
public sealed partial class EpisodeRowViewModel(int season, int number, string? name, Action<EpisodeRowViewModel> changed) : ObservableObject
{
    public int Number { get; } = number;
    public string Code { get; } = $"S{season:00}E{number:00}";

    [ObservableProperty]
    public partial string Name { get; set; } = name ?? string.Empty;

    partial void OnNameChanged(string value) => changed(this);
}
