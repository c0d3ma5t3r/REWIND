using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Rewind.App.Services;
using Rewind.App.ViewModels;
using Rewind.App.Views;

namespace Rewind.App;

public partial class App : Application
{
    private AppServices? _services;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _services = new AppServices();
            var window = new MainWindow();
            var vm = new MainWindowViewModel(_services, new WindowDialogService(window));
            window.DataContext = vm;
            desktop.MainWindow = window;
            // Waited for, so HandBrakeCLI and makemkvcon stop with REWIND instead of writing on into files
            // that the next start resumes from.
            desktop.Exit += (_, _) => Task.Run(async () => await _services.DisposeAsync()).Wait(TimeSpan.FromSeconds(10));
            vm.Start();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
