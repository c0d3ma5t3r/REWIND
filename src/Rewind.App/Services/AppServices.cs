using Rewind.Core.Drives;
using Rewind.Core.Processes;
using Rewind.Core.Ripping;
using Rewind.Core.Ripping.MakeMkv;
using Rewind.Core.Settings;
using Rewind.Core.Subtitles;

namespace Rewind.App.Services;

/// <summary>The app's services, built once at start-up.</summary>
public sealed class AppServices : IAsyncDisposable
{
    public AppServices()
    {
        Log = new AppLog();
        Runner = new ProcessRunner(Log.Add);
        SettingsStore = new SettingsStore();
        Settings = SettingsStore.Load();
        if (SettingsStore.LoadProblem is { } problem) Log.Add(problem);
        Ripper = new MakeMkvRipper(Runner, () => Settings.EffectiveMakeMkvCon, () => Settings.MakeMkvMinLengthSeconds,
            () => new MakeMkvRunOptions(Settings.MakeMkvNoScan, Settings.MakeMkvCacheMegabytes));
        // REWIND_SYSFS_BLOCK points the drive scan at a fake /sys/class/block, for testing without drives.
        var sysBlock = Environment.GetEnvironmentVariable("REWIND_SYSFS_BLOCK") is { Length: > 0 } fake ? fake : "/sys/class/block";
        DriveMonitor = new DriveMonitor(new DriveScanner(Runner, sysBlock), Runner);
        Encoder = new Rewind.Core.Transcode.HandBrakeEncoder(Runner, () => Settings.Encode);
        Checker = new Rewind.Core.Integrity.VideoChecker(Runner);
        Checks = Rewind.Core.Integrity.VideoCheckStore.Default();
        Repairer = new Rewind.Core.Integrity.VideoRepairer(Encoder, Checker, Checks);
        RipQueue = new RipQueue(Ripper, new RipQueueOptions
        {
            MaxParallelRips = () => Settings.MaxParallelRips,
            ScratchFolder = () => Settings.ScratchFolder,
            Splitter = new MkvSplitter(Runner),
            Encoder = Encoder,
            Checker = Checker,
            CheckFiles = () => Settings.CheckFilesForDamage,
            CheckStore = Checks,
        });
        // REWIND_MPV_ARGS adds mpv options, such as "--vo=null --ao=null" for testing without a screen.
        Player = new Rewind.Core.Playback.MpvPlayer(Runner, () => Settings.EffectiveMpv)
        {
            ExtraArguments = (Environment.GetEnvironmentVariable("REWIND_MPV_ARGS") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries),
        };
        Probe = new Rewind.Core.Library.MediaProbe(Runner);
        Version = typeof(AppServices).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        Http = Rewind.Core.Keys.KeySetup.CreateHttpClient(Version);
        Account = OpenSubtitlesAccount.Load();
        // REWIND_OPENSUBTITLES_URL points at a fake server, for testing without an account.
        var api = Environment.GetEnvironmentVariable("REWIND_OPENSUBTITLES_URL") is { Length: > 0 } url ? new Uri(url) : null;
        OpenSubtitles = new OpenSubtitlesClient(Http, () => Account, Version, baseUri: api);
        EpisodeChecker = new EpisodeChecker(new DiscSubtitleReader(Runner), OpenSubtitles);
    }

    public Rewind.Core.Transcode.HandBrakeEncoder Encoder { get; }

    /// <summary>Checks files for skips and damage, while ripping and from the Library.</summary>
    public Rewind.Core.Integrity.VideoChecker Checker { get; }

    /// <summary>The latest check of each saved file.</summary>
    public Rewind.Core.Integrity.VideoCheckStore Checks { get; }

    public Rewind.Core.Integrity.VideoRepairer Repairer { get; }

    public string Version { get; }
    public HttpClient Http { get; }

    public AppLog Log { get; }
    public IProcessRunner Runner { get; }
    public SettingsStore SettingsStore { get; }
    public AppSettings Settings { get; }
    public IDiscRipper Ripper { get; }
    public DriveMonitor DriveMonitor { get; }
    public RipQueue RipQueue { get; }
    public Rewind.Core.Playback.MpvPlayer Player { get; }
    public Rewind.Core.Library.MediaProbe Probe { get; }

    /// <summary>The OpenSubtitles key and login; replaced when Settings are saved.</summary>
    public OpenSubtitlesAccount Account { get; set; }

    public OpenSubtitlesClient OpenSubtitles { get; }
    public EpisodeChecker EpisodeChecker { get; }

    /// <summary>Whether TV discs wait for their episodes to be compared with known subtitles.</summary>
    public bool ChecksEpisodes => Settings.CheckEpisodeSubtitles && Account.HasKey;

    /// <summary>Cancelled when REWIND closes, to stop background work outside the rip queue.</summary>
    public CancellationToken Closing => _closing.Token;

    private readonly CancellationTokenSource _closing = new();

    public void SaveSettings() => SettingsStore.Save(Settings);

    public async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync();
        Http.Dispose();
        await DriveMonitor.DisposeAsync();
        await RipQueue.DisposeAsync();
        await Player.DisposeAsync();
    }
}

/// <summary>Recent commands and their exit codes, kept in memory for troubleshooting.</summary>
public sealed class AppLog
{
    private readonly LinkedList<string> _lines = new();

    public void Add(string line)
    {
        lock (_lines)
        {
            _lines.AddLast($"{DateTime.Now:HH:mm:ss} {line}");
            while (_lines.Count > 500) _lines.RemoveFirst();
        }
        // LogFile listens to Trace, so this also reaches ~/.local/state/rewind/rewind.log.
        System.Diagnostics.Trace.WriteLine(line);
    }

    public IReadOnlyList<string> Snapshot()
    {
        lock (_lines) return _lines.ToList();
    }
}
