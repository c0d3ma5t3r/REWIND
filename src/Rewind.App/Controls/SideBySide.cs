using Avalonia;
using Avalonia.Controls;

namespace Rewind.App.Controls;

/// <summary>Puts its children side by side at equal widths and heights, or under each other when it is narrower than <see cref="StackBelow"/>.</summary>
public sealed class SideBySide : Panel
{
    private const double Gap = 14;

    public static readonly StyledProperty<double> StackBelowProperty = AvaloniaProperty.Register<SideBySide, double>(nameof(StackBelow), 560);

    static SideBySide() => AffectsMeasure<SideBySide>(StackBelowProperty);

    public double StackBelow
    {
        get => GetValue(StackBelowProperty);
        set => SetValue(StackBelowProperty, value);
    }

    private List<Control> Shown => Children.Where(c => c.IsVisible).ToList();

    private bool Stacks(double width) => width < StackBelow;

    private static double Share(double width, int count) => Math.Max(0, (width - Gap * (count - 1)) / count);

    protected override Size MeasureOverride(Size availableSize)
    {
        var shown = Shown;
        if (shown.Count == 0) return default;
        var stacked = Stacks(availableSize.Width);
        var width = stacked ? availableSize.Width : Share(availableSize.Width, shown.Count);
        foreach (var child in shown) child.Measure(new Size(width, stacked ? double.PositiveInfinity : availableSize.Height));
        return stacked
            ? new Size(shown.Max(c => c.DesiredSize.Width), shown.Sum(c => c.DesiredSize.Height) + Gap * (shown.Count - 1))
            : new Size(shown.Sum(c => c.DesiredSize.Width) + Gap * (shown.Count - 1), shown.Max(c => c.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var shown = Shown;
        if (shown.Count == 0) return finalSize;
        var stacked = Stacks(finalSize.Width);
        var share = Share(finalSize.Width, shown.Count);
        double at = 0;
        foreach (var child in shown)
        {
            child.Arrange(stacked
                ? new Rect(0, at, finalSize.Width, child.DesiredSize.Height)
                : new Rect(at, 0, share, finalSize.Height));
            at += (stacked ? child.DesiredSize.Height : share) + Gap;
        }
        return finalSize;
    }
}
