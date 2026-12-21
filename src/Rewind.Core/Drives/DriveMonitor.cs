using Rewind.Core.Processes;

namespace Rewind.Core.Drives;

/// <summary>
/// Keeps the drive list current. It rescans every couple of seconds (this also works inside a
/// Flatpak sandbox, where udev events often do not arrive) and rescans at once when
/// <c>udevadm monitor</c> reports a block-device event for an optical drive.
/// </summary>
public sealed class DriveMonitor : IAsyncDisposable
{
    private readonly IDriveScanner _scanner;
    private readonly IProcessRunner _runner;
    private readonly TimeSpan _interval;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private Task? _udevTask;
    private IReadOnlyList<OpticalDrive> _current = Array.Empty<OpticalDrive>();

    public DriveMonitor(IDriveScanner scanner, IProcessRunner runner, TimeSpan? interval = null)
    {
        _scanner = scanner;
        _runner = runner;
        _interval = interval ?? TimeSpan.FromSeconds(2);
    }

    /// <summary>Raised on a background thread whenever a drive or disc changes.</summary>
    public event Action<IReadOnlyList<OpticalDrive>>? DrivesChanged;

    /// <summary>Raised when a scan fails, with the reason.</summary>
    public event Action<Exception>? ScanFailed;

    public IReadOnlyList<OpticalDrive> Current => _current;

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
        _udevTask = Task.Run(() => WatchUdevAsync(_cts.Token));
    }

    /// <summary>Asks for a rescan now instead of at the next tick.</summary>
    public void RescanNow()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* a rescan is already pending */ }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var first = true;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var drives = await _scanner.ScanAsync(ct).ConfigureAwait(false);
                if (first || !drives.SequenceEqual(_current))
                {
                    _current = drives;
                    first = false;
                    DrivesChanged?.Invoke(drives);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                ScanFailed?.Invoke(ex);
            }

            try { await _wake.WaitAsync(_interval, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task WatchUdevAsync(CancellationToken ct)
    {
        var udevadm = _runner.Resolve("udevadm");
        if (udevadm is null) return;
        try
        {
            await _runner.RunAsync(
                new ProcessSpec(udevadm, "monitor", "--udev", "--subsystem-match=block"),
                onStdOut: line =>
                {
                    // e.g. "UDEV  [1234.5678] change   /devices/.../block/sr0 (block)"
                    if (line.Contains("/sr", StringComparison.Ordinal)) RescanNow();
                },
                cancellationToken: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // Polling still works without the monitor.
            ScanFailed?.Invoke(ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_cts is null) return;
        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(new[] { _loop, _udevTask }.OfType<Task>()).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        _cts.Dispose();
        _cts = null;
    }
}
