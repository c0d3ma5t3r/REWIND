using System.Threading.Channels;
using Rewind.Core.Storage;

namespace Rewind.Core.Ripping;

public enum RipJobState
{
    Queued,
    Running,
    Done,
    Failed,
    Cancelled,
}

/// <summary>One disc's worth of titles to save. Updated by <see cref="RipQueue"/> as it runs.</summary>
public sealed class RipJob
{
    internal readonly CancellationTokenSource Cancellation = new();
    private readonly List<string> _saved = new();

    public RipJob(string device, string discName, string root, IReadOnlyList<PlannedTitle> titles)
    {
        Device = device;
        DiscName = discName;
        Root = root;
        Titles = titles;
    }

    public string Id { get; } = Guid.NewGuid().ToString("N")[..12];
    public string Device { get; }
    public string DiscName { get; }
    public string Root { get; }
    public IReadOnlyList<PlannedTitle> Titles { get; }

    public RipJobState State { get; internal set; } = RipJobState.Queued;

    /// <summary>Index into <see cref="Titles"/> of the title being saved.</summary>
    public int CurrentIndex { get; internal set; }

    /// <summary>Progress over all of the job's titles, 0 to 1.</summary>
    public double Fraction { get; internal set; }

    public string? Step { get; internal set; }
    public string? Error { get; internal set; }
    public DateTimeOffset? StartedAt { get; internal set; }

    public IReadOnlyList<string> SavedFiles
    {
        get { lock (_saved) return _saved.ToList(); }
    }

    internal void AddSaved(string path)
    {
        lock (_saved) _saved.Add(path);
    }

    /// <summary>Estimated time left, from progress so far.</summary>
    public TimeSpan? Remaining
    {
        get
        {
            if (StartedAt is not { } start || Fraction <= 0.01 || State != RipJobState.Running) return null;
            var elapsed = DateTimeOffset.UtcNow - start;
            return TimeSpan.FromSeconds(elapsed.TotalSeconds * (1 - Fraction) / Fraction);
        }
    }

    /// <summary>Space the finished files need: the sizes makemkvcon reported, plus 2%.</summary>
    public long RequiredBytes => (long)(Titles.Sum(t => t.Title.SizeBytes) * 1.02);
}

/// <summary>
/// Runs rips one disc job at a time. Each title is written to a hidden temp folder inside the library
/// root, then moved to its final name, so a media server never scans a half-written file.
/// </summary>
public sealed class RipQueue : IAsyncDisposable
{
    public const string PartialFolderName = ".rewind-partial";

    private readonly IDiscRipper _ripper;
    private readonly Channel<RipJob> _channel = Channel.CreateUnbounded<RipJob>();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private readonly List<RipJob> _jobs = new();

    public RipQueue(IDiscRipper ripper)
    {
        _ripper = ripper;
        _worker = Task.Run(WorkAsync);
    }

    /// <summary>Raised on a background thread whenever a job's state or progress changes.</summary>
    public event Action<RipJob>? JobChanged;

    public IReadOnlyList<RipJob> Jobs
    {
        get { lock (_jobs) return _jobs.ToList(); }
    }

    /// <summary>Problems that would make the job fail; an empty list means it can start.</summary>
    public static IReadOnlyList<string> Preflight(RipJob job, Func<string, long?>? freeSpace = null)
    {
        var problems = new List<string>();
        if (job.Titles.Count == 0) problems.Add("Check at least one title.");

        var dupes = job.Titles.GroupBy(t => t.TargetPath, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key);
        problems.AddRange(dupes.Select(d => $"Two titles would be saved as {d}."));
        problems.AddRange(job.Titles.Where(t => File.Exists(t.TargetPath)).Select(t => $"{t.TargetPath} already exists."));

        var free = (freeSpace ?? FreeSpace.GetAvailableBytes)(job.Root);
        if (free is { } f && f < job.RequiredBytes)
            problems.Add($"Not enough space in {job.Root}: needs {FreeSpace.Format(job.RequiredBytes)}, {FreeSpace.Format(f)} free.");
        return problems;
    }

    public void Enqueue(RipJob job)
    {
        lock (_jobs) _jobs.Add(job);
        JobChanged?.Invoke(job);
        _channel.Writer.TryWrite(job);
    }

    public void Cancel(RipJob job)
    {
        job.Cancellation.Cancel();
        if (job.State == RipJobState.Queued)
        {
            job.State = RipJobState.Cancelled;
            JobChanged?.Invoke(job);
        }
    }

    private async Task WorkAsync()
    {
        try
        {
            await foreach (var job in _channel.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                if (job.State == RipJobState.Cancelled) continue;
                await RunJobAsync(job).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RunJobAsync(RipJob job)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(job.Cancellation.Token, _stop.Token);
        var ct = linked.Token;
        var partialDir = Path.Combine(job.Root, PartialFolderName, job.Id);

        job.State = RipJobState.Running;
        job.StartedAt = DateTimeOffset.UtcNow;
        JobChanged?.Invoke(job);

        try
        {
            var problems = Preflight(job);
            if (problems.Count > 0) throw new RipFailedException(string.Join(' ', problems));

            var totalBytes = Math.Max(1, job.Titles.Sum(t => Math.Max(1, t.Title.SizeBytes)));
            long doneBytes = 0;
            for (var i = 0; i < job.Titles.Count; i++)
            {
                var planned = job.Titles[i];
                var weight = Math.Max(1, planned.Title.SizeBytes);
                job.CurrentIndex = i;
                var titleDir = Path.Combine(partialDir, planned.Title.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));

                // Reported synchronously on makemkvcon's output thread, so updates stay in order.
                var direct = new SyncProgress(p =>
                {
                    job.Fraction = (doneBytes + p.Fraction * weight) / totalBytes;
                    job.Step = p.Step;
                    JobChanged?.Invoke(job);
                });

                var file = await _ripper.RipTitleAsync(job.Device, planned.Title.Id, titleDir, direct, ct).ConfigureAwait(false);

                Directory.CreateDirectory(Path.GetDirectoryName(planned.TargetPath)!);
                File.Move(file, planned.TargetPath, overwrite: false);
                job.AddSaved(planned.TargetPath);
                doneBytes += weight;
                job.Fraction = (double)doneBytes / totalBytes;
                JobChanged?.Invoke(job);
            }

            job.State = RipJobState.Done;
            job.Step = $"Saved {job.Titles.Count} title(s)";
        }
        catch (OperationCanceledException)
        {
            job.State = RipJobState.Cancelled;
            job.Step = "Cancelled";
        }
        catch (Exception ex)
        {
            job.State = RipJobState.Failed;
            job.Error = ex.Message;
        }
        finally
        {
            TryDelete(partialDir);
            TryDeleteIfEmpty(Path.Combine(job.Root, PartialFolderName));
            JobChanged?.Invoke(job);
        }
    }

    private sealed class SyncProgress(Action<RipProgress> report) : IProgress<RipProgress>
    {
        public void Report(RipProgress value) => report(value);
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteIfEmpty(string dir)
    {
        try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public async ValueTask DisposeAsync()
    {
        _channel.Writer.TryComplete();
        await _stop.CancelAsync().ConfigureAwait(false);
        try { await _worker.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        _stop.Dispose();
    }
}
