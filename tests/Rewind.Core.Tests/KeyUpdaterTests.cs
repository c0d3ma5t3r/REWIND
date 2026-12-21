using System.IO.Compression;
using System.Net;
using System.Text;
using Rewind.Core.Keys;

namespace Rewind.Core.Tests;

public class KeyUpdaterTests : IDisposable
{
    private const string BetaKey = "T-AbCdEfGhIjKlMnOpQrStUvWxYz0123456789abcdefghijklmnopqrstuvwxyz@_AB";
    private readonly string _dir = Directory.CreateTempSubdirectory("rewind-keyupd-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private static HttpClient Http(Func<HttpRequestMessage, HttpResponseMessage> respond) => new(new Handler(respond));

    private static string ForumHtml(string key) =>
        $"<div class=\"content\">The current beta key is:<br><div class=\"codebox\"><pre><code>{key}</code></pre></div>This key is valid until end of February 2027.</div>";

    private static string KeyDb(int entries)
    {
        var sb = new StringBuilder("; KEYDB.cfg\n");
        for (var i = 0; i < entries; i++) sb.Append($"0x{i:X40} = Disc {i} | D | 2020-01-01 | V | 0x00\n");
        return sb.ToString();
    }

    [Fact]
    public void Parses_the_key_and_expiry_from_the_forum_post()
    {
        var (key, until) = BetaKeyUpdater.Parse(ForumHtml(BetaKey));
        Assert.Equal(BetaKey, key);
        Assert.Equal("end of February 2027", until);
    }

    [Fact]
    public async Task Writes_a_new_beta_key_and_keeps_other_settings()
    {
        var conf = Path.Combine(_dir, "settings.conf");
        File.WriteAllLines(conf, ["#", "app_DestinationType = \"2\"", "app_Key = \"T-old\""]);
        var updater = new BetaKeyUpdater(Http(_ => Ok(ForumHtml(BetaKey))), conf);

        var result = await updater.UpdateAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Changed);
        var lines = File.ReadAllLines(conf);
        Assert.Contains($"app_Key = \"{BetaKey}\"", lines);
        Assert.Contains("app_DestinationType = \"2\"", lines);
        Assert.Single(lines, l => l.StartsWith("app_Key"));
    }

    [Fact]
    public async Task Never_replaces_a_purchased_key()
    {
        var conf = Path.Combine(_dir, "settings.conf");
        File.WriteAllLines(conf, ["app_Key = \"M-purchased-key\""]);
        var updater = new BetaKeyUpdater(Http(_ => Ok(ForumHtml(BetaKey))), conf);

        var result = await updater.UpdateAsync(TestContext.Current.CancellationToken);

        Assert.False(result.Changed);
        Assert.Contains("app_Key = \"M-purchased-key\"", File.ReadAllLines(conf));
    }

    [Fact]
    public async Task Installs_keydb_to_every_target_and_keeps_a_backup()
    {
        var a = Path.Combine(_dir, "MakeMKV", "KEYDB.cfg");
        var b = Path.Combine(_dir, "aacs", "KEYDB.cfg");
        Directory.CreateDirectory(Path.GetDirectoryName(a)!);
        File.WriteAllText(a, "old");
        Uri? asked = null;
        var updater = new KeyDbUpdater(Http(r => { asked = r.RequestUri; return Ok(KeyDb(1500)); }), [a, b]);

        var result = await updater.UpdateAsync(TestContext.Current.CancellationToken);

        Assert.Equal("https://fvonline-db.bplaced.net/fv_download.php?lang=eng", asked!.ToString());
        Assert.True(result.Changed);
        Assert.Equal(1500, result.Entries);
        Assert.Equal(KeyDbUpdater.Sha256(Encoding.UTF8.GetBytes(KeyDb(1500))), result.NewSha256);
        Assert.Equal(KeyDbUpdater.Sha256OfFile(a), result.NewSha256);
        Assert.Equal(KeyDbUpdater.Sha256(Encoding.UTF8.GetBytes("old")), result.OldSha256);
        Assert.Equal(1500, KeyFiles.ReadKeyDb(a).Entries);
        Assert.Equal(1500, KeyFiles.ReadKeyDb(b).Entries);
        Assert.Equal("old", File.ReadAllText(a + ".bak"));
    }

    [Fact]
    public async Task Leaves_the_files_alone_when_the_sha256_matches()
    {
        var target = Path.Combine(_dir, "KEYDB.cfg");
        File.WriteAllText(target, KeyDb(1500));
        var before = File.GetLastWriteTimeUtc(target);
        var updater = new KeyDbUpdater(Http(_ => Ok(KeyDb(1500))), [target]);

        var result = await updater.UpdateAsync(TestContext.Current.CancellationToken);

        Assert.False(result.Changed);
        Assert.Equal(result.OldSha256, result.NewSha256);
        Assert.Empty(result.InstalledTo);
        Assert.False(File.Exists(target + ".bak"));
        Assert.Equal(before, File.GetLastWriteTimeUtc(target));
    }

    [Fact]
    public async Task Updates_only_the_copy_that_differs()
    {
        var a = Path.Combine(_dir, "a", "KEYDB.cfg");
        var b = Path.Combine(_dir, "b", "KEYDB.cfg");
        Directory.CreateDirectory(Path.GetDirectoryName(a)!);
        File.WriteAllText(a, KeyDb(1300));
        var updater = new KeyDbUpdater(Http(_ => Ok(KeyDb(1300))), [a, b]);

        var result = await updater.UpdateAsync(TestContext.Current.CancellationToken);

        Assert.Equal([b], result.InstalledTo);
        Assert.Equal(KeyDbUpdater.Sha256OfFile(a), KeyDbUpdater.Sha256OfFile(b));
    }

    [Fact]
    public async Task Asks_for_the_english_file()
    {
        Uri? asked = null;
        var updater = new KeyDbUpdater(Http(r => { asked = r.RequestUri; return Ok(KeyDb(1100)); }), [Path.Combine(_dir, "KEYDB.cfg")]);
        await updater.UpdateAsync(TestContext.Current.CancellationToken);
        Assert.Equal("lang=eng", asked!.Query.TrimStart('?'));
    }

    [Fact]
    public async Task Reads_keydb_from_a_zip()
    {
        var zipped = new MemoryStream();
        using (var zip = new ZipArchive(zipped, ZipArchiveMode.Create, leaveOpen: true))
        await using (var w = new StreamWriter(zip.CreateEntry("keydb.cfg").Open()))
            await w.WriteAsync(KeyDb(1200));
        var target = Path.Combine(_dir, "KEYDB.cfg");
        var updater = new KeyDbUpdater(Http(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipped.ToArray()) }), [target]);

        var result = await updater.UpdateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1200, result.Entries);
    }

    [Fact]
    public async Task Rejects_a_download_that_is_not_a_keydb_and_leaves_the_old_file()
    {
        var target = Path.Combine(_dir, "KEYDB.cfg");
        File.WriteAllText(target, "old");
        var updater = new KeyDbUpdater(Http(_ => Ok("<html>Service unavailable</html>")), [target]);

        await Assert.ThrowsAsync<InvalidDataException>(() => updater.UpdateAsync(TestContext.Current.CancellationToken));
        Assert.Equal("old", File.ReadAllText(target));
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
