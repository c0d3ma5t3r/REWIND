using System.Text.Json;
using Rewind.Core.Drives;
using Rewind.Core.Processes;

namespace Rewind.Core.Playback;

/// <summary>A chapter of what is playing.</summary>
public sealed record PlayerChapter(int Index, string Title, TimeSpan Start);

/// <summary>An audio or subtitle track mpv found. Id is mpv's track id for aid/sid.</summary>
public sealed record PlayerTrack(int Id, string Type, string Label, bool Selected);

/// <summary>What the player is doing now; a new snapshot is published on every change.</summary>
public sealed record PlayerState
{
    public bool IsRunning { get; init; }
    public string? Source { get; init; }
    public string? Title { get; init; }
    public bool Paused { get; init; }
    public bool Idle { get; init; } = true;
    public TimeSpan Position { get; init; }
    public TimeSpan Duration { get; init; }
    public int? Chapter { get; init; }
    public double Volume { get; init; } = 100;
    public IReadOnlyList<PlayerChapter> Chapters { get; init; } = [];
    public IReadOnlyList<PlayerTrack> Audio { get; init; } = [];
    public IReadOnlyList<PlayerTrack> Subtitles { get; init; } = [];
    public string? Error { get; init; }
}

/// <summary>
/// Plays discs and files in mpv's own window and controls it over the JSON IPC socket. mpv is started
/// once with --idle and kept running between files; closing its window ends it, and the next Play
/// starts it again. In the Flatpak mpv runs on the host, so the socket lives in the app's folder under
/// $XDG_RUNTIME_DIR/app/&lt;id&gt;, which the host and the sandbox share.
/// </summary>
public sealed class MpvPlayer : IAsyncDisposable
{
    private static readonly string[] Observed =
        ["pause", "idle-active", "time-pos", "duration", "chapter", "chapter-list", "track-list", "media-title", "path", "volume"];

    private readonly IProcessRunner _runner;
    private readonly Func<string> _mpv;
    private readonly object _gate = new();
    private MpvIpcClient? _client;
    private CancellationTokenSource? _processCts;
    private Task? _process;
    private PlayerState _state = new();

    public MpvPlayer(IProcessRunner runner, Func<string>? mpvExecutable = null)
    {
        _runner = runner;
        _mpv = mpvExecutable ?? (() => "mpv");
    }

    /// <summary>More mpv options for each start, such as --vo=null in tests.</summary>
    public IReadOnlyList<string> ExtraArguments { get; init; } = [];

    /// <summary>Raised on a background thread with each new state.</summary>
    public event Action<PlayerState>? StateChanged;

    public PlayerState State
    {
        get { lock (_gate) return _state; }
    }

    /// <summary>The IPC socket path, in a folder both the Flatpak sandbox and the host can reach.</summary>
    public static string SocketPath()
    {
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var dir = runtime is { Length: > 0 }
            ? HostSandbox.IsFlatpak && Environment.GetEnvironmentVariable("FLATPAK_ID") is { Length: > 0 } id
                ? Path.Combine(runtime, "app", id)
                : Path.Combine(runtime, "rewind")
            : Path.Combine(Path.GetTempPath(), "rewind-" + Environment.UserName);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, $"mpv-{Environment.ProcessId}.sock");
    }

    /// <summary>The mpv URL and options for a disc: bd://longest or dvd:// (the main feature), or a title.</summary>
    public static (string Url, string[] Options, Dictionary<string, string> Env) ForDisc(OpticalDrive drive, int? title = null)
    {
        if (drive.Media.Kind == MediaKind.Dvd)
            return ($"dvd://{title?.ToString(System.Globalization.CultureInfo.InvariantCulture)}", [$"dvd-device={drive.Device}"], []);
        var t = title?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "longest";
        // Blu-ray keys come from libmmbd (MakeMKV's library), which libbluray loads in place of libaacs/libbdplus.
        return ($"bd://{t}", [$"bluray-device={drive.Device}"],
            new() { ["LIBAACS_PATH"] = "libmmbd", ["LIBBDPLUS_PATH"] = "libmmbd" });
    }

    public Task PlayDiscAsync(OpticalDrive drive, CancellationToken cancellationToken = default)
    {
        var (url, options, env) = ForDisc(drive);
        return PlayAsync(url, options, env, cancellationToken);
    }

    public Task PlayFileAsync(string path, CancellationToken cancellationToken = default) =>
        PlayAsync(path, [], [], cancellationToken);

    /// <summary>
    /// Loads <paramref name="url"/>. Disc device options and key-library variables have to be set when mpv
    /// starts, so a disc after a different kind of source restarts mpv.
    /// </summary>
    public async Task PlayAsync(string url, string[] options, Dictionary<string, string> env, CancellationToken cancellationToken = default)
    {
        var needsRestart = env.Count > 0 && !_startedWithDiscEnv;
        if (_client is { IsConnected: true } && needsRestart) await QuitAsync().ConfigureAwait(false);
        if (_client is not { IsConnected: true }) await StartAsync(env, cancellationToken).ConfigureAwait(false);

        foreach (var o in options)
        {
            var eq = o.IndexOf('=');
            await _client!.SetPropertyAsync(o[..eq], o[(eq + 1)..], cancellationToken).ConfigureAwait(false);
        }
        Update(s => s with { Source = url, Error = null });
        await _client!.CommandAsync(["loadfile", url, "replace"], cancellationToken).ConfigureAwait(false);
    }

    private bool _startedWithDiscEnv;

    private async Task StartAsync(Dictionary<string, string> env, CancellationToken cancellationToken)
    {
        var exe = _runner.Resolve(_mpv()) ?? throw new InvalidOperationException(
            "mpv was not found. The AppImage includes it; with the Flatpak or a source build, install mpv, or set its path in Settings.");
        var socket = SocketPath();
        if (File.Exists(socket)) File.Delete(socket);

        string[] args =
        [
            "--idle=yes", "--force-window=yes", "--keep-open=yes", "--title=REWIND · ${media-title}",
            $"--input-ipc-server={socket}", "--no-terminal", .. ExtraArguments,
        ];
        var spec = new ProcessSpec(exe, args)
        {
            Environment = env.Count > 0 ? env : null,
        };

        var cts = new CancellationTokenSource();
        _processCts = cts;
        _startedWithDiscEnv = env.Count > 0;
        _process = Task.Run(async () =>
        {
            string? error = null;
            try
            {
                var result = await _runner.RunAsync(spec, cancellationToken: cts.Token).ConfigureAwait(false);
                if (!result.Succeeded) error = result.StdErr.LastOrDefault() ?? $"mpv exited with code {result.ExitCode}.";
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            Update(_ => new PlayerState { Error = error });
        }, CancellationToken.None);

        var client = await MpvIpcClient.ConnectAsync(socket, TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        client.PropertyChanged += OnProperty;
        client.Disconnected += () => Update(_ => new PlayerState());
        _client = client;
        Update(s => s with { IsRunning = true });
        foreach (var p in Observed) await client.ObserveAsync(p, cancellationToken).ConfigureAwait(false);
    }

    public Task TogglePauseAsync() => Run(c => c.CommandAsync("cycle", "pause"));

    public Task SeekAsync(TimeSpan position) =>
        Run(c => c.CommandAsync("seek", position.TotalSeconds, "absolute"));

    public Task SeekRelativeAsync(double seconds) => Run(c => c.CommandAsync("seek", seconds, "relative"));

    public Task SetChapterAsync(int index) => Run(c => c.SetPropertyAsync("chapter", index));

    public Task NextChapterAsync() => Run(c => c.CommandAsync("add", "chapter", 1));

    public Task PreviousChapterAsync() => Run(c => c.CommandAsync("add", "chapter", -1));

    /// <summary>Selects an audio track by mpv track id.</summary>
    public Task SetAudioAsync(int id) => Run(c => c.SetPropertyAsync("aid", id));

    /// <summary>Selects a subtitle track by mpv track id, or turns subtitles off with null.</summary>
    public Task SetSubtitleAsync(int? id) => Run(c => c.SetPropertyAsync("sid", id is { } i ? i : "no"));

    public Task SetVolumeAsync(double volume) => Run(c => c.SetPropertyAsync("volume", Math.Clamp(volume, 0, 130)));

    public Task StopAsync() => Run(c => c.CommandAsync("stop"));

    public async Task QuitAsync()
    {
        if (_client is { IsConnected: true } c)
        {
            try { await c.CommandAsync("quit").WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or TimeoutException or MpvCommandException) { }
        }
        await ShutdownAsync().ConfigureAwait(false);
    }

    private async Task Run(Func<MpvIpcClient, Task> action)
    {
        if (_client is not { IsConnected: true } c) return;
        try { await action(c).ConfigureAwait(false); }
        catch (MpvCommandException ex) { Update(s => s with { Error = ex.Message }); }
        catch (IOException) { }
        catch (TimeoutException) { }
    }

    private void OnProperty(string name, JsonElement? v)
    {
        switch (name)
        {
            case "pause": Update(s => s with { Paused = v?.ValueKind == JsonValueKind.True }); break;
            case "idle-active": Update(s => s with { Idle = v?.ValueKind == JsonValueKind.True }); break;
            case "time-pos": Update(s => s with { Position = Seconds(v) }); break;
            case "duration": Update(s => s with { Duration = Seconds(v) }); break;
            case "chapter": Update(s => s with { Chapter = v is { ValueKind: JsonValueKind.Number } c && c.GetInt32() >= 0 ? c.GetInt32() : null }); break;
            case "volume": Update(s => s with { Volume = v is { ValueKind: JsonValueKind.Number } n ? n.GetDouble() : s.Volume }); break;
            case "media-title": Update(s => s with { Title = v?.ValueKind == JsonValueKind.String ? v.Value.GetString() : null }); break;
            case "chapter-list": Update(s => s with { Chapters = ParseChapters(v) }); break;
            case "track-list":
                var tracks = ParseTracks(v);
                Update(s => s with
                {
                    Audio = tracks.Where(t => t.Type == "audio").ToList(),
                    Subtitles = tracks.Where(t => t.Type == "sub").ToList(),
                });
                break;
        }
    }

    private static TimeSpan Seconds(JsonElement? v) =>
        v is { ValueKind: JsonValueKind.Number } n ? TimeSpan.FromSeconds(Math.Max(0, n.GetDouble())) : TimeSpan.Zero;

    internal static IReadOnlyList<PlayerChapter> ParseChapters(JsonElement? v)
    {
        if (v is not { ValueKind: JsonValueKind.Array } list) return [];
        var i = 0;
        return list.EnumerateArray().Select(c =>
        {
            var index = i++;
            var title = c.TryGetProperty("title", out var t) && t.GetString() is { Length: > 0 } s ? s : $"Chapter {index + 1}";
            var start = c.TryGetProperty("time", out var tm) && tm.ValueKind == JsonValueKind.Number ? tm.GetDouble() : 0;
            return new PlayerChapter(index, title, TimeSpan.FromSeconds(start));
        }).ToList();
    }

    internal static IReadOnlyList<PlayerTrack> ParseTracks(JsonElement? v)
    {
        if (v is not { ValueKind: JsonValueKind.Array } list) return [];
        var tracks = new List<PlayerTrack>();
        foreach (var t in list.EnumerateArray())
        {
            if (!t.TryGetProperty("id", out var id) || !t.TryGetProperty("type", out var type)) continue;
            string? Str(string p) => t.TryGetProperty(p, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() : null;
            var parts = new List<string>();
            if (Str("lang") is { } lang) parts.Add(lang);
            if (Str("title") is { } title) parts.Add(title);
            if (Str("codec") is { } codec) parts.Add(codec);
            if (t.TryGetProperty("demux-channel-count", out var ch) && ch.ValueKind == JsonValueKind.Number) parts.Add($"{ch.GetInt32()} ch");
            var label = $"#{id.GetInt32()} " + (parts.Count > 0 ? string.Join(" · ", parts) : "track");
            var selected = t.TryGetProperty("selected", out var sel) && sel.ValueKind == JsonValueKind.True;
            tracks.Add(new PlayerTrack(id.GetInt32(), type.GetString() ?? string.Empty, label, selected));
        }
        return tracks;
    }

    private void Update(Func<PlayerState, PlayerState> change)
    {
        PlayerState next;
        lock (_gate)
        {
            next = change(_state);
            if (next == _state) return;
            _state = next;
        }
        StateChanged?.Invoke(next);
    }

    private async Task ShutdownAsync()
    {
        var client = _client;
        _client = null;
        if (client is not null) await client.DisposeAsync().ConfigureAwait(false);
        if (_processCts is { } cts)
        {
            // Give mpv a moment to exit on its own after "quit" before it is stopped.
            if (_process is { } p) await Task.WhenAny(p, Task.Delay(2000)).ConfigureAwait(false);
            await cts.CancelAsync().ConfigureAwait(false);
            if (_process is { } q) await Task.WhenAny(q, Task.Delay(5000)).ConfigureAwait(false);
            cts.Dispose();
        }
        _processCts = null;
        _process = null;
        Update(_ => new PlayerState());
    }

    public async ValueTask DisposeAsync() => await QuitAsync().ConfigureAwait(false);
}
