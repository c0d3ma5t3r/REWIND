using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Rewind.App.Views;

public partial class RipView : UserControl
{
    /// <summary>Below this width the disc list is narrower.</summary>
    private const double WideWidth = 1000;

    private ScrollViewer? _page;

    public RipView() => InitializeComponent();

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

    /// <summary>
    /// Fills the window: the page's own margin (in MainWindow) comes off the height. In a very low window
    /// the panes keep their least height and the page scrolls instead.
    /// </summary>
    private void FitHeight()
    {
        if (_page is null || _page.Viewport.Height <= 0) return;
        var margin = (_page.Content as Control)?.Margin ?? default;
        Root.Height = Math.Max(420, _page.Viewport.Height - margin.Top - margin.Bottom);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Panes.ColumnDefinitions[0].Width = new GridLength(e.NewSize.Width < WideWidth ? 270 : 330);
    }
}
