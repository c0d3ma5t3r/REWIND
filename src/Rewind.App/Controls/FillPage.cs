using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Rewind.App.Controls;

/// <summary>
/// Gives a page the window's height, so its panes can fill it and scroll on their own. In a window lower
/// than <see cref="LeastHeight"/> the whole page scrolls instead.
/// </summary>
public sealed class FillPage : Decorator
{
    public static readonly StyledProperty<double> LeastHeightProperty = AvaloniaProperty.Register<FillPage, double>(nameof(LeastHeight), 420);

    private ScrollViewer? _page;

    public double LeastHeight
    {
        get => GetValue(LeastHeightProperty);
        set => SetValue(LeastHeightProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _page = this.FindAncestorOfType<ScrollViewer>();
        if (_page is null) return;
        _page.PropertyChanged += OnPageChanged;
        FitHeight();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_page is not null) _page.PropertyChanged -= OnPageChanged;
        _page = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnPageChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ScrollViewer.ViewportProperty) FitHeight();
    }

    /// <summary>The page's own margin (in MainWindow) comes off the height.</summary>
    private void FitHeight()
    {
        if (_page is null || _page.Viewport.Height <= 0) return;
        var margin = (_page.Content as Control)?.Margin ?? default;
        Height = Math.Max(LeastHeight, _page.Viewport.Height - margin.Top - margin.Bottom);
    }
}
