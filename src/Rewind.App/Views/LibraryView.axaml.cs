using Avalonia.Controls;
using Rewind.App.ViewModels;

namespace Rewind.App.Views;

public partial class LibraryView : UserControl
{
    /// <summary>About how wide a cover is; as many as fit go side by side.</summary>
    private const double CoverWidth = 145;

    public LibraryView()
    {
        InitializeComponent();
        Sections.SizeChanged += (_, _) => FitColumns();
        DataContextChanged += (_, _) => FitColumns();
    }

    private void FitColumns()
    {
        if (DataContext is LibraryViewModel vm && Sections.Bounds.Width > 0)
            vm.Columns = Math.Max(2, (int)(Sections.Bounds.Width / CoverWidth));
    }
}
