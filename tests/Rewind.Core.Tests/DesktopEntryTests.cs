using Rewind.Core.Settings;

namespace Rewind.Core.Tests;

public class DesktopEntryTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "rewind-xdg-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_home)) Directory.Delete(_home, true);
    }

    [Fact]
    public void Install_writes_the_menu_entry_and_icon_and_Remove_takes_them_away()
    {
        var entry = new DesktopEntry(_home);
        entry.Install("/home/me/Apps/REWIND-0.4.0-x86_64.AppImage", new MemoryStream([1, 2, 3]));

        Assert.True(entry.IsInstalled);
        var text = File.ReadAllText(entry.DesktopFile);
        Assert.Contains("Exec=/home/me/Apps/REWIND-0.4.0-x86_64.AppImage", text);
        Assert.Contains("Icon=io.github.c0d3ma5t3r.REWIND", text);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(entry.IconFile));

        Assert.True(entry.Remove());
        Assert.False(File.Exists(entry.DesktopFile));
        Assert.False(File.Exists(entry.IconFile));
    }

    [Fact]
    public void Remove_leaves_an_entry_REWIND_did_not_write()
    {
        var entry = new DesktopEntry(_home);
        Directory.CreateDirectory(Path.GetDirectoryName(entry.DesktopFile)!);
        File.WriteAllText(entry.DesktopFile, "[Desktop Entry]\nExec=rewind\n");

        Assert.False(entry.Remove());
        Assert.True(File.Exists(entry.DesktopFile));
    }

    [Theory]
    [InlineData("/opt/rewind/rewind", "/opt/rewind/rewind")]
    [InlineData("/home/me/My Apps/REWIND.AppImage", "\"/home/me/My Apps/REWIND.AppImage\"")]
    [InlineData("/home/me/$x/a", "\"/home/me/\\$x/a\"")]
    public void Exec_paths_are_quoted_per_the_spec(string path, string expected)
    {
        Assert.Equal(expected, DesktopEntry.Quote(path));
    }
}
