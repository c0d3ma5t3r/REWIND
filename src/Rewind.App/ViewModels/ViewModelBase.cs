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

public sealed class NavItem(string key, string label, ViewModelBase page) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public ViewModelBase Page { get; } = page;
}
