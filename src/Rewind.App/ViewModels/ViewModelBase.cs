using CommunityToolkit.Mvvm.ComponentModel;

namespace Rewind.App.ViewModels;

public abstract class ViewModelBase : ObservableObject
{
}

/// <summary>A screen that is planned for a later milestone.</summary>
public sealed class PlaceholderViewModel(string title, string description, string milestone) : ViewModelBase
{
    public string Title { get; } = title;
    public string Description { get; } = description;
    public string Milestone { get; } = milestone;
}

public sealed partial class NavItem(string key, string label, ViewModelBase page) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public ViewModelBase Page { get; } = page;

    /// <summary>A small count beside the label, such as the number of dependency updates.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBadge))]
    public partial string? Badge { get; set; }

    public bool HasBadge => !string.IsNullOrEmpty(Badge);
}
