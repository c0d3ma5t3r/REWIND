using Avalonia;
using Rewind.App.Services;

namespace Rewind.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // "--install" / "--uninstall" add or remove the app-menu entry without opening a window,
        // for example: ./REWIND-0.4.0-x86_64.AppImage --install
        if (args is ["--install" or "--install-desktop"]) return DesktopIntegration.Install(Console.Out);
        if (args is ["--uninstall" or "--remove-desktop"]) return DesktopIntegration.Remove(Console.Out);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    // Also used by the IDE previewer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
