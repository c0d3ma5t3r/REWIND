namespace Rewind.Core.Settings;

/// <summary>
/// Adds REWIND to the desktop's app menu for an AppImage (or a self-contained build): a .desktop file in
/// ~/.local/share/applications and an icon in ~/.local/share/icons, the per-user places every
/// freedesktop.org menu reads. The Flatpak installs its own entry, so it never needs this.
/// </summary>
public sealed class DesktopEntry
{
    public const string AppId = "io.github.c0d3ma5t3r.REWIND";

    private readonly string _dataHome;

    public DesktopEntry(string? dataHome = null) => _dataHome = dataHome ?? XdgPaths.DataHome;

    public string DesktopFile => Path.Combine(_dataHome, "applications", AppId + ".desktop");
    public string IconFile => Path.Combine(_dataHome, "icons", "hicolor", "256x256", "apps", AppId + ".png");

    public bool IsInstalled => File.Exists(DesktopFile);

    /// <summary>The program the menu entry should start: the AppImage file itself when running from one.</summary>
    public static string? CurrentExecutable()
    {
        if (Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } appImage) return appImage;
        var path = Environment.ProcessPath;
        // "dotnet run" runs through the dotnet host, which can't be a menu entry.
        if (path is null || Path.GetFileNameWithoutExtension(path) == "dotnet") return null;
        return path;
    }

    /// <summary>The menu entry's text, with Exec pointing at <paramref name="executable"/>.</summary>
    public static string Render(string executable) =>
        $"""
        [Desktop Entry]
        Type=Application
        Name=REWIND
        GenericName=Blu-ray and DVD Ripper
        Comment=Play and rip Blu-rays and DVDs you own to MKV
        Exec={Quote(executable)}
        TryExec={executable}
        Icon={AppId}
        Terminal=false
        Categories=AudioVideo;Video;Player;
        Keywords=bluray;dvd;rip;makemkv;mkv;jellyfin;
        StartupWMClass=rewind
        X-REWIND-Installed-By=REWIND

        """;

    public void Install(string executable, Stream icon)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DesktopFile)!);
        Directory.CreateDirectory(Path.GetDirectoryName(IconFile)!);
        using (var file = File.Create(IconFile)) icon.CopyTo(file);
        File.WriteAllText(DesktopFile, Render(executable));
    }

    /// <summary>Removes the entry and icon, but only an entry REWIND wrote, never one installed some other way.</summary>
    public bool Remove()
    {
        if (!IsInstalled || !File.ReadAllText(DesktopFile).Contains("X-REWIND-Installed-By=REWIND", StringComparison.Ordinal))
            return false;
        File.Delete(DesktopFile);
        if (File.Exists(IconFile)) File.Delete(IconFile);
        return true;
    }

    /// <summary>Exec quoting from the Desktop Entry spec: quote when needed, escaping \ " ` and $.</summary>
    internal static string Quote(string path)
    {
        if (path.All(c => char.IsAsciiLetterOrDigit(c) || "/._-+".Contains(c))) return path;
        var escaped = path.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$");
        return $"\"{escaped}\"";
    }
}
