using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Rewind.Core.Drives;
using Rewind.Core.Playback;

namespace Rewind.Core.Tests;

public class MpvIpcTests
{
    /// <summary>A stand-in for mpv's IPC server: answers each request and can push events.</summary>
    private sealed class FakeMpv : IAsyncDisposable
    {
        private readonly Socket _listener;
        private Socket? _peer;
        public string Path { get; }
        public List<JsonElement> Requests { get; } = new();

        public FakeMpv()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"rewind-test-{Guid.NewGuid():N}.sock");
            _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _listener.Bind(new UnixDomainSocketEndPoint(Path));
            _listener.Listen(1);
        }

        public async Task ServeAsync(Func<JsonElement, string?> reply)
        {
            _peer = await _listener.AcceptAsync();
            using var stream = new NetworkStream(_peer, ownsSocket: false);
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync() is { } line)
            {
                var req = JsonDocument.Parse(line).RootElement.Clone();
                lock (Requests) Requests.Add(req);
                if (reply(req) is { } answer) await SendAsync(answer);
            }
        }

        public Task SendAsync(string line) =>
            _peer!.SendAsync(Encoding.UTF8.GetBytes(line + "\n"), SocketFlags.None);

        public ValueTask DisposeAsync()
        {
            _peer?.Dispose();
            _listener.Dispose();
            File.Delete(Path);
            return ValueTask.CompletedTask;
        }
    }

    private static string Ok(JsonElement req, string data = "null") =>
        $"{{\"data\":{data},\"request_id\":{req.GetProperty("request_id").GetInt64()},\"error\":\"success\"}}";

    [Fact]
    public async Task Commands_get_their_own_reply_and_events_arrive_in_between()
    {
        await using var mpv = new FakeMpv();
        var serve = mpv.ServeAsync(req =>
        {
            var cmd = req.GetProperty("command");
            return cmd[0].GetString() switch
            {
                "get_property" => "{\"event\":\"file-loaded\"}\n" + Ok(req, "42.5"),
                "set_property" => $"{{\"request_id\":{req.GetProperty("request_id").GetInt64()},\"error\":\"property not found\"}}",
                _ => Ok(req),
            };
        });

        await using var client = await MpvIpcClient.ConnectAsync(mpv.Path, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var events = new List<string>();
        client.EventReceived += (name, _) => { lock (events) events.Add(name); };

        var pos = await client.GetPropertyAsync("time-pos", TestContext.Current.CancellationToken);
        Assert.Equal(42.5, pos!.Value.GetDouble());
        Assert.Contains("file-loaded", events);

        var ex = await Assert.ThrowsAsync<MpvCommandException>(() => client.SetPropertyAsync("nope", 1, TestContext.Current.CancellationToken));
        Assert.Contains("property not found", ex.Message);

        await client.CommandAsync(["loadfile", "/tmp/a.mkv", "replace"], TestContext.Current.CancellationToken);
        var last = mpv.Requests[^1].GetProperty("command");
        Assert.Equal(["loadfile", "/tmp/a.mkv", "replace"], last.EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task Observed_properties_raise_PropertyChanged()
    {
        await using var mpv = new FakeMpv();
        var serve = mpv.ServeAsync(req => Ok(req));
        await using var client = await MpvIpcClient.ConnectAsync(mpv.Path, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var got = new TaskCompletionSource<double>();
        client.PropertyChanged += (name, v) => { if (name == "volume") got.TrySetResult(v!.Value.GetDouble()); };

        await client.ObserveAsync("volume", TestContext.Current.CancellationToken);
        var observe = mpv.Requests[^1].GetProperty("command");
        Assert.Equal("observe_property", observe[0].GetString());
        await mpv.SendAsync($"{{\"event\":\"property-change\",\"id\":{observe[1].GetInt64()},\"name\":\"volume\",\"data\":80}}");

        Assert.Equal(80, await got.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Disconnect_is_reported_and_pending_commands_fail()
    {
        var mpv = new FakeMpv();
        var serve = mpv.ServeAsync(_ => null);
        await using var client = await MpvIpcClient.ConnectAsync(mpv.Path, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var gone = new TaskCompletionSource();
        client.Disconnected += () => gone.TrySetResult();

        var pending = client.CommandAsync(["cycle", "pause"], TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        await mpv.DisposeAsync();

        await gone.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<Exception>(() => pending);
        Assert.False(client.IsConnected);
    }

    [Fact]
    public void Chapters_and_tracks_parse_from_mpv_json()
    {
        var chapters = MpvPlayer.ParseChapters(JsonDocument.Parse(
            """[{"title":"Opening","time":0},{"time":312.5}]""").RootElement);
        Assert.Equal(2, chapters.Count);
        Assert.Equal("Opening", chapters[0].Title);
        Assert.Equal("Chapter 2", chapters[1].Title);
        Assert.Equal(TimeSpan.FromSeconds(312.5), chapters[1].Start);

        var tracks = MpvPlayer.ParseTracks(JsonDocument.Parse("""
            [{"id":1,"type":"video","codec":"h264"},
             {"id":1,"type":"audio","lang":"eng","codec":"truehd","demux-channel-count":8,"selected":true},
             {"id":2,"type":"audio","lang":"fra","title":"Commentary","codec":"ac3"},
             {"id":1,"type":"sub","lang":"eng","codec":"hdmv_pgs_subtitle"}]
            """).RootElement);
        Assert.Equal(4, tracks.Count);
        var eng = tracks.Single(t => t.Type == "audio" && t.Id == 1);
        Assert.True(eng.Selected);
        Assert.Equal("#1 eng · truehd · 8 ch", eng.Label);
        Assert.Equal("#2 fra · Commentary · ac3", tracks.Single(t => t.Type == "audio" && t.Id == 2).Label);
    }

    [Fact]
    public void Discs_use_the_right_url_and_device()
    {
        var dvd = new OpticalDrive("/dev/sr1", "Drive", DriveBus.Usb, new DiscMedia(MediaKind.Dvd, false, "X"), BurnCapabilities.None);
        var (url, options, env) = MpvPlayer.ForDisc(dvd);
        Assert.Equal("dvd://", url);
        Assert.Equal(["dvd-device=/dev/sr1"], options);
        Assert.Empty(env);

        var bd = dvd with { Media = new DiscMedia(MediaKind.BluRay, false, "X") };
        (url, options, env) = MpvPlayer.ForDisc(bd);
        Assert.Equal("bd://longest", url);
        Assert.Equal(["bluray-device=/dev/sr1"], options);
        Assert.Equal("libmmbd", env["LIBAACS_PATH"]);
    }
}
