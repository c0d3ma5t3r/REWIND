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
        LogFile.Start(typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");
        var gpu = UseGpu();
        LogFile.Write(gpu ? "Drawing with the graphics card (OpenGL)" : "Drawing with the CPU (software rendering)");
        try
        {
            BuildAvaloniaApp(gpu).StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            LogFile.Write($"REWIND stopped: {ex}");
            throw;
        }
        return 0;
    }

    // Also used by the IDE previewer.
    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(gpu: true);

    private static AppBuilder BuildAvaloniaApp(bool gpu)
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace(Avalonia.Logging.LogEventLevel.Warning);
        // Software rendering keeps the window drawing when a driver loses its OpenGL surface, as NVIDIA's
        // can while the screen is locked (the window then stays blank until REWIND is restarted).
        if (!gpu)
        {
            builder = builder
                .With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Software] });
        }
        return builder;
    }

    /// <summary>REWIND_RENDERING=gpu or software overrides the Settings choice, for trying one without the other.</summary>
    private static bool UseGpu() => Environment.GetEnvironmentVariable("REWIND_RENDERING")?.ToLowerInvariant() switch
    {
        "gpu" or "opengl" => true,
        "software" or "cpu" => false,
        _ => new Rewind.Core.Settings.SettingsStore().Load().GpuRendering,
    };
}
