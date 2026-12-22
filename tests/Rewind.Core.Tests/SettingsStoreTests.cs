using Rewind.Core.Settings;

namespace Rewind.Core.Tests;

public class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rewind-settings-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void Settings_round_trip_through_the_file()
    {
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        var s = new AppSettings { MoviesRoot = "/nas/Movies", ShowsRoot = "/nas/Shows", BatchSeriesTitle = "Doctor Who" };
        store.Save(s);

        var loaded = store.Load();
        Assert.Equal("/nas/Movies", loaded.MoviesRoot);
        Assert.Equal("/nas/Shows", loaded.ShowsRoot);
        Assert.Equal("Doctor Who", loaded.BatchSeriesTitle);
        Assert.Null(store.LoadProblem);
    }

    [Fact]
    public void A_setting_from_another_version_keeps_the_others()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, """
            {
              "MoviesRoot": "/nas/Movies",
              "ShowsRoot": "/nas/Shows",
              "RipOutput": "SomethingNewer",
              "SettingFromTheFuture": 42
            }
            """);
        var store = new SettingsStore(path);

        var loaded = store.Load();

        Assert.Equal("/nas/Movies", loaded.MoviesRoot);
        Assert.Equal("/nas/Shows", loaded.ShowsRoot);
        Assert.Equal(Rewind.Core.Transcode.RipOutput.Lossless, loaded.RipOutput);
        Assert.Contains("RipOutput", store.LoadProblem);
        Assert.True(File.Exists(path + ".bad"));
    }
}
