using Avalonia;
using Avalonia.Controls;

namespace Rewind.App.Views;

public partial class RipView : UserControl
{
    /// <summary>Below this width the titles and the naming panel are stacked instead of side by side.</summary>
    private const double TwoColumnWidth = 980;

    public RipView() => InitializeComponent();

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var stacked = e.NewSize.Width < TwoColumnWidth;
        Grid.SetColumn(RightColumn, stacked ? 0 : 2);
        Grid.SetRow(RightColumn, stacked ? 1 : 0);
        Grid.SetColumnSpan(RightColumn, stacked ? 3 : 1);
        RightColumn.Margin = stacked ? new Thickness(0, 16, 0, 0) : default;
        Grid.SetColumnSpan(Columns.Children[0], stacked ? 3 : 1);
        Columns.ColumnDefinitions[2].Width = stacked ? new GridLength(0) : GridLength.Star;
    }
}
