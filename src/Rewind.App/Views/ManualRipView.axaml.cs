using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Rewind.App.ViewModels;

namespace Rewind.App.Views;

public partial class ManualRipView : UserControl
{
    /// <summary>Below this width the titles and the naming panel are stacked instead of side by side. Episode rows need more room.</summary>
    private const double MovieWidth = 680, TvWidth = 980;

    private RipViewModel? _vm;

    public ManualRipView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
        _vm = DataContext as RipViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnVmChanged;
        Arrange(Bounds.Width);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Arrange(e.NewSize.Width);
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RipViewModel.IsTv)) Arrange(Bounds.Width);
    }

    private void Arrange(double width)
    {
        if (width <= 0) return;
        var stacked = width < (_vm?.IsTv == true ? TvWidth : MovieWidth);
        Grid.SetColumn(RightColumn, stacked ? 0 : 2);
        Grid.SetRow(RightColumn, stacked ? 1 : 0);
        Grid.SetColumnSpan(RightColumn, stacked ? 3 : 1);
        RightColumn.Margin = stacked ? new Thickness(0, 14, 0, 0) : default;
        Grid.SetColumnSpan(Columns.Children[0], stacked ? 3 : 1);
        Columns.ColumnDefinitions[1].Width = new GridLength(stacked ? 0 : 14);
        Columns.ColumnDefinitions[2].Width = stacked ? new GridLength(0) : GridLength.Star;
    }
}
