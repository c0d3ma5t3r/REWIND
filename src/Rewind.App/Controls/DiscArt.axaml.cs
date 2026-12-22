using Avalonia;
using Avalonia.Controls;

namespace Rewind.App.Controls;

/// <summary>A drawing of a disc, shiny when recorded and plain when blank or missing.</summary>
public partial class DiscArt : UserControl
{
    public static readonly StyledProperty<bool> IsBlankProperty = AvaloniaProperty.Register<DiscArt, bool>(nameof(IsBlank));

    public DiscArt() => InitializeComponent();

    public bool IsBlank
    {
        get => GetValue(IsBlankProperty);
        set => SetValue(IsBlankProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsBlankProperty) return;
        Shine.IsVisible = !IsBlank;
        Blank.IsVisible = IsBlank;
    }
}
