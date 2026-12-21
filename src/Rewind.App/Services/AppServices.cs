using Rewind.Core.Drives;
using Rewind.Core.Processes;
using Rewind.Core.Ripping;
using Rewind.Core.Ripping.MakeMkv;
using Rewind.Core.Settings;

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
        Ripper = new MakeMkvRipper(Runner, () => Settings.EffectiveMakeMkvCon, () => Settings.MakeMkvMinLengthSeconds);
        // REWIND_SYSFS_BLOCK points the drive scan at a fake /sys/class/block, for testing without drives.
        var sysBlock = Environment.GetEnvironmentVariable("REWIND_SYSFS_BLOCK") is { Length: > 0 } fake ? fake : "/sys/class/block";
        DriveMonitor = new DriveMonitor(new DriveScanner(Runner, sysBlock), Runner);
        RipQueue = new RipQueue(Ripper);
    }

    public AppLog Log { get; }
    public IProcessRunner Runner { get; }
    public SettingsStore SettingsStore { get; }
    public AppSettings Settings { get; }
    public IDiscRipper Ripper { get; }
    public DriveMonitor DriveMonitor { get; }
    public RipQueue RipQueue { get; }

    public void SaveSettings() => SettingsStore.Save(Settings);

    public async ValueTask DisposeAsync()
    {
        await DriveMonitor.DisposeAsync();
        await RipQueue.DisposeAsync();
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
        System.Diagnostics.Trace.WriteLine(line);
    }

    public IReadOnlyList<string> Snapshot()
    {
        lock (_lines) return _lines.ToList();
    }
}
