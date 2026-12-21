using Rewind.Core.Processes;
using Rewind.Core.Settings;

namespace Rewind.App.Services;

/// <summary>Adds or removes REWIND's app-menu entry, from Settings or from the command line.</summary>
public static class DesktopIntegration
{
    /// <summary>True when an app-menu entry makes sense: not in the Flatpak (it has its own) and not under "dotnet run".</summary>
    public static bool IsAvailable => !HostSandbox.IsFlatpak && DesktopEntry.CurrentExecutable() is not null;

    public static bool IsInstalled => new DesktopEntry().IsInstalled;

    /// <summary>Returns a sentence saying what happened.</summary>
    public static string InstallNow()
    {
        if (HostSandbox.IsFlatpak) return "The Flatpak already has an app-menu entry.";
        if (DesktopEntry.CurrentExecutable() is not { } exe)
            return "Run REWIND from the AppImage or a published build to add it to the app menu.";
        using var icon = typeof(DesktopIntegration).Assembly.GetManifestResourceStream("rewind-icon.png")
                         ?? throw new InvalidOperationException("The icon is missing from the build.");
        var entry = new DesktopEntry();
        entry.Install(exe, icon);
        Refresh(entry);
        return $"Added REWIND to the app menu ({entry.DesktopFile}). If you move the AppImage, add it again.";
    }

    public static string RemoveNow()
    {
        var entry = new DesktopEntry();
        if (!entry.Remove()) return "REWIND has no app-menu entry of its own to remove.";
        Refresh(entry);
        return "Removed REWIND from the app menu.";
    }

    internal static int Install(TextWriter output)
    {
        try { output.WriteLine(InstallNow()); return 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            output.WriteLine($"Could not add the app-menu entry: {ex.Message}");
            return 1;
        }
    }

    internal static int Remove(TextWriter output)
    {
        try { output.WriteLine(RemoveNow()); return 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"Could not remove the app-menu entry: {ex.Message}");
            return 1;
        }
    }

    /// <summary>Most menus watch the folder; these make the rest notice now. Both are optional.</summary>
    private static void Refresh(DesktopEntry entry)
    {
        TryRun("update-desktop-database", Path.GetDirectoryName(entry.DesktopFile)!);
        TryRun("gtk-update-icon-cache", "-q", "-t", Path.GetFullPath(Path.Combine(Path.GetDirectoryName(entry.IconFile)!, "..", "..")));
    }

    private static void TryRun(string tool, params string[] args)
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(tool, args)
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            });
            p?.WaitForExit(5000);
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }
}
