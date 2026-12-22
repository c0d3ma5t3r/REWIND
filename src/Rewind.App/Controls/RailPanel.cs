using Avalonia;
using Avalonia.Controls;

namespace Rewind.App.Controls;

/// <summary>
/// Stacks the menu's items from the top, with the last <see cref="BottomCount"/> at the bottom, so
/// one list (one selection, one arrow-key order) can hold both groups.
/// </summary>
public sealed class RailPanel : Panel
{
    public static readonly StyledProperty<int> BottomCountProperty = AvaloniaProperty.Register<RailPanel, int>(nameof(BottomCount));

    static RailPanel() => AffectsArrange<RailPanel>(BottomCountProperty);

    public int BottomCount
    {
        get => GetValue(BottomCountProperty);
        set => SetValue(BottomCountProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0, height = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            width = Math.Max(width, child.DesiredSize.Width);
            height += child.DesiredSize.Height;
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var total = Children.Sum(c => c.DesiredSize.Height);
        var firstBottom = Children.Count - BottomCount;
        double y = 0;
        for (var i = 0; i < Children.Count; i++)
        {
            if (i == firstBottom) y += Math.Max(0, finalSize.Height - total);
            var height = Children[i].DesiredSize.Height;
            Children[i].Arrange(new Rect(0, y, finalSize.Width, height));
            y += height;
        }
        return finalSize;
    }
}
