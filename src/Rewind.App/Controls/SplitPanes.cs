using Avalonia.Controls;

namespace Rewind.App.Controls;

/// <summary>A list on the left (column 0) and the chosen item's details on the right (column 2). The list narrows with the window.</summary>
public sealed class SplitPanes : Grid
{
    private const double WideWidth = 1000, WideList = 330, NarrowList = 270;

    public SplitPanes() => ColumnDefinitions = new ColumnDefinitions($"{WideList},14,*");

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        ColumnDefinitions[0].Width = new GridLength(e.NewSize.Width < WideWidth ? NarrowList : WideList);
    }
}
