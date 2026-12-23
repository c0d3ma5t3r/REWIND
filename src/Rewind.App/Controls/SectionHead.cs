using Avalonia;
using Avalonia.Automation;
using Avalonia.Media;

namespace Rewind.App.Controls;

/// <summary>A line of the Settings menu: an icon, the section's name and what is set in it now. Styled in Theme.axaml.</summary>
public sealed class SectionHead : Avalonia.Controls.Primitives.TemplatedControl
{
    public static readonly StyledProperty<Geometry?> IconProperty = AvaloniaProperty.Register<SectionHead, Geometry?>(nameof(Icon));
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<SectionHead, string?>(nameof(Title));
    public static readonly StyledProperty<string?> SummaryProperty = AvaloniaProperty.Register<SectionHead, string?>(nameof(Summary));

    static SectionHead() => TitleProperty.Changed.AddClassHandler<SectionHead>((h, e) => AutomationProperties.SetName(h, e.NewValue as string));

    public Geometry? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Summary
    {
        get => GetValue(SummaryProperty);
        set => SetValue(SummaryProperty, value);
    }
}
