using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Rewind.App.ViewModels;

public abstract class ViewModelBase : ObservableObject
{
}

/// <summary>A screen that is planned for a later milestone.</summary>
public sealed class PlaceholderViewModel(string title, string headline, string description) : ViewModelBase
{
    public string Title { get; } = title;
    public string Headline { get; } = headline;
    public string Description { get; } = description;
}

public sealed partial class NavItem(string key, string label, Geometry icon, ViewModelBase page) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public Geometry Icon { get; } = icon;
    public ViewModelBase Page { get; } = page;

    /// <summary>A small count beside the label, such as the number of dependency updates or discs to review.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBadge))]
    public partial string? Badge { get; set; }

    public bool HasBadge => !string.IsNullOrEmpty(Badge);
}
