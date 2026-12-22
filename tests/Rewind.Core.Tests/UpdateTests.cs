using Rewind.Core.Keys;
using Rewind.Core.Updates;

namespace Rewind.Core.Tests;

public class UpdateTests
{
    private const string GitHubJson = """
        [
          {"tag_name":"v0.43.0-rc1","prerelease":true,"draft":false,"body":"rc","html_url":"u0","published_at":"2027-01-10T00:00:00Z"},
          {"tag_name":"v0.43.0","prerelease":false,"draft":false,"body":"New: things","html_url":"https://github.com/mpv-player/mpv/releases/tag/v0.43.0","published_at":"2027-01-20T10:00:00Z"},
          {"tag_name":"v0.42.0","prerelease":false,"draft":false,"body":"Old","html_url":"u2","published_at":"2026-08-01T00:00:00Z"},
          {"tag_name":"v0.44.0","prerelease":false,"draft":true,"body":"draft","html_url":"u3","published_at":null}
        ]
        """;

    private const string ChangeLog = """
        2026-12-01: Version 1.5.2
        - BD-J: don't let IXC calls block disc shutdown
        - Fix RLE decoding

        2026-08-31: Version 1.5.1
        - Fix out-of-bounds write

        2026-07-14: Version 1.5.0
        - Expose dynamic range
        """;

    [Fact]
    public void GitHub_releases_skip_drafts_and_prereleases()
    {
        var releases = ReleaseSources.ParseGitHubReleases(GitHubJson);
        Assert.Equal(["0.43.0", "0.42.0"], releases.Select(r => r.Version));
        Assert.Equal("New: things", releases[0].Notes);
        Assert.Equal(new DateTime(2027, 1, 20, 10, 0, 0, DateTimeKind.Utc), releases[0].Date);
    }

    [Fact]
    public void LibBluray_changelog_is_split_per_version()
    {
        var releases = ReleaseSources.ParseLibBlurayChangeLog(ChangeLog);
        Assert.Equal(["1.5.2", "1.5.1", "1.5.0"], releases.Select(r => r.Version));
        Assert.Equal("- BD-J: don't let IXC calls block disc shutdown\n- Fix RLE decoding", releases[0].Notes!.ReplaceLineEndings("\n"));
        Assert.Equal(new DateTime(2026, 12, 1), releases[0].Date!.Value.Date);
    }

    [Fact]
    public void MakeMkv_version_comes_from_the_download_links()
    {
        var html = """<a href="https://www.makemkv.com/download/makemkv-bin-2.1.1.tar.gz">bin</a> <a href="/download/makemkv-oss-2.1.1.tar.gz">oss</a> <a href="old/makemkv-oss-2.1.0.tar.gz">""";
        Assert.Equal("2.1.1", ReleaseSources.ParseMakeMkvDownloads(html)[0].Version);
    }

    [Theory]
    [InlineData("1.10.0", "1.9.9", 1)]
    [InlineData("1.5", "1.5.0", 0)]
    [InlineData("0.42.0", "0.43.0", -1)]
    public void Versions_compare_numerically(string a, string b, int sign) =>
        Assert.Equal(sign, Math.Sign(ReleaseSources.Compare(a, b)));

    [Fact]
    public void Newer_releases_are_listed_against_the_pinned_version()
    {
        var dep = UpdateChecker.Dependencies.Single(d => d.Name == "libbluray");
        var status = UpdateChecker.Compare(dep with { Pinned = "1.5.1" }, ReleaseSources.ParseLibBlurayChangeLog(ChangeLog));
        Assert.True(status.HasUpdate);
        Assert.Equal("1.5.2", status.Latest);
        Assert.Equal(["1.5.2"], status.Newer.Select(r => r.Version));

        var current = UpdateChecker.Compare(dep with { Pinned = "1.5.2" }, ReleaseSources.ParseLibBlurayChangeLog(ChangeLog));
        Assert.False(current.HasUpdate);
    }

    [Fact]
    public async Task Checker_fetches_each_source_and_reports_failures()
    {
        using var http = new HttpClient(new StubHandler(req => req.RequestUri!.Host switch
        {
            "api.github.com" => (200, GitHubJson),
            "code.videolan.org" => (200, ChangeLog),
            _ => (500, "down"),
        }));
        var report = await new UpdateChecker(http).CheckAsync(cancellationToken: TestContext.Current.CancellationToken);

        var mpv = report.Dependencies.Single(d => d.Name == "mpv");
        Assert.Equal("0.43.0", mpv.Latest);
        Assert.Equal(["0.43.0"], mpv.Newer.Select(r => r.Version));
        Assert.NotNull(report.Dependencies.Single(d => d.Name == "MakeMKV").Error);
        Assert.Equal(report.Dependencies.Count(d => d.HasUpdate), report.UpdateCount);

        var path = Path.Combine(Path.GetTempPath(), $"rewind-updates-{Guid.NewGuid():N}.json");
        try
        {
            UpdateChecker.Save(report, path);
            var loaded = UpdateChecker.LoadCached(path);
            Assert.NotNull(loaded);
            Assert.Equal("0.43.0", loaded.Dependencies.Single(d => d.Name == "mpv").Latest);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task GitHub_rate_limit_is_explained()
    {
        using var http = new HttpClient(new StubHandler(req => (403, "{\"message\":\"API rate limit exceeded\"}"), rateLimited: true));
        var dep = UpdateChecker.Dependencies.Single(d => d.Name == "mpv");
        var report = await new UpdateChecker(http).CheckAsync([dep], TestContext.Current.CancellationToken);
        Assert.Contains("hourly limit", report.Dependencies[0].Error);
    }

    [Fact]
    public void Pins_match_the_packaging_files()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Directory.Build.props"))) root = Path.GetDirectoryName(root)!;
        string Env(string file, string key) => File.ReadLines(Path.Combine(root, "packaging", file))
            .Single(l => l.StartsWith(key + "=", StringComparison.Ordinal))[(key.Length + 1)..];

        Assert.Equal(Env("mpv/versions.env", "MPV_VERSION"), PinnedVersions.Mpv);
        Assert.Equal(Env("mpv/versions.env", "LIBBLURAY_VERSION"), PinnedVersions.LibBluray);
        Assert.Equal(Env("makemkv/versions.env", "MAKEMKV_VERSION"), PinnedVersions.MakeMkv);
        Assert.Equal(Env("handbrake/versions.env", "HANDBRAKE_VERSION"), PinnedVersions.HandBrake);
        var app = File.ReadAllText(Path.Combine(root, "src", "Rewind.App", "Rewind.App.csproj"));
        Assert.Contains($"<PackageReference Include=\"Avalonia\" Version=\"{PinnedVersions.Avalonia}\" />", app);
    }

    [Theory]
    [InlineData("end of February 2027", 2027, 2, 28)]
    [InlineData("end of February 2028", 2028, 2, 29)]
    [InlineData("February 15, 2027", 2027, 2, 15)]
    [InlineData("15th February 2027", 2027, 2, 15)]
    [InlineData("2027-03-01", 2027, 3, 1)]
    [InlineData("April 2027", 2027, 4, 30)]
    public void Beta_key_expiry_is_read(string text, int y, int m, int d) =>
        Assert.Equal(new DateOnly(y, m, d), BetaKeyExpiry.Parse(text));

    [Fact]
    public void Beta_key_expiry_handles_nonsense() => Assert.Null(BetaKeyExpiry.Parse("whenever"));

    private sealed class StubHandler(Func<HttpRequestMessage, (int Status, string Body)> reply, bool rateLimited = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, body) = reply(request);
            var response = new HttpResponseMessage((System.Net.HttpStatusCode)status) { Content = new StringContent(body) };
            if (rateLimited) response.Headers.Add("X-RateLimit-Remaining", "0");
            return Task.FromResult(response);
        }
    }
}
