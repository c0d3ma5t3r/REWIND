using System.Runtime.InteropServices;
using Rewind.Core.Storage;

namespace Rewind.Core.Ripping;

public enum RipJobState
{
    Queued,

    /// <summary>makemkvcon is reading the disc. The drive is busy.</summary>
    Ripping,

    /// <summary>The disc is done and the drive is free; files are still being copied to the library.</summary>
    Writing,

    Done,
    Failed,
    Cancelled,

    /// <summary>
    /// The disc has been read and the drive is free, but the files wait, unnamed, until the names are
    /// approved (<see cref="RipQueue.Approve"/>) or the rip is discarded.
    /// </summary>
    AwaitingReview,
}

/// <summary>One disc's worth of titles to save. Updated by <see cref="RipQueue"/> as it runs.</summary>
public sealed class RipJob
{
    internal CancellationTokenSource Cancellation { get; private set; } = new();

    /// <summary>The job's latest run. A resumed job waits for the one before it to finish cleaning up.</summary>
    internal Task Work { get; set; } = Task.CompletedTask;

    private readonly List<string> _saved = new();
    private long _writtenWeight;

    public RipJob(string device, string discName, string root, IReadOnlyList<PlannedTitle> titles)
    {
        Device = device;
        DiscName = discName;
        Root = root;
        Titles = titles;
    }

    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public string Device { get; }
    public string DiscName { get; }
    public string Root { get; private set; }

    /// <summary>The titles and where they go. For a held job, the suggestion until <see cref="RipQueue.Approve"/> sets the final names.</summary>
    public IReadOnlyList<PlannedTitle> Titles { get; private set; }

    /// <summary>
    /// Read the disc, then keep the files until the names are approved, instead of saving them straight
    /// away. Used by auto-rip, whose names are guesses.
    /// </summary>
    public bool HoldForReview { get; init; }

    /// <summary>The app's own notes on a held job (its suggested names and why it was held), saved with the files.</summary>
    public string? ReviewData { get; set; }

    /// <summary>The read files of a held job, by title id.</summary>
    public IReadOnlyDictionary<int, string> HeldFiles { get; internal set; } = new Dictionary<int, string>();

    /// <summary>The folder a held job's files wait in.</summary>
    public string? HeldFolder { get; internal set; }

    public bool IsHeld => State == RipJobState.AwaitingReview;

    /// <summary>The folder of a job whose disc was read and whose files are still being saved, kept so the work can resume.</summary>
    public string? ResumeFolder { get; internal set; }

    /// <summary>True for a job picked up again after REWIND was interrupted.</summary>
    public bool Resumed { get; internal set; }

    /// <summary>
    /// Stopped or failed after its disc was read, with the read files kept: <see cref="RipQueue.Resume"/>
    /// carries on without the disc, and <see cref="RipQueue.Discard"/> deletes the files.
    /// </summary>
    public bool CanResume => ResumeFolder is not null && (State is RipJobState.Cancelled or RipJobState.Failed);

    /// <summary>Stopped by hand, so it waits for Resume, also after REWIND restarts.</summary>
    internal bool Stopped { get; set; }

    /// <summary>Clears what the interrupted run left, before the job runs again.</summary>
    internal void PrepareToResume()
    {
        Cancellation = new CancellationTokenSource();
        Stopped = false;
        Resumed = true;
        Error = null;
        WriteFraction = 0;
        Interlocked.Exchange(ref _writtenWeight, 0);
        Interlocked.Exchange(ref _encodes, 0);
        CountEarlierEncodes();
    }

    private readonly HashSet<string> _placed = new(StringComparer.Ordinal);

    /// <summary>Files already saved in the library, which a resumed job doesn't make again.</summary>
    public IReadOnlyList<string> Placed
    {
        get { lock (_placed) return _placed.ToList(); }
    }

    internal bool IsPlaced(string path)
    {
        lock (_placed) return _placed.Contains(path);
    }

    internal void MarkPlaced(string path)
    {
        lock (_placed) _placed.Add(path);
    }

    /// <summary>
    /// For a disc read again after a rip of it failed half way: the files that rip had already saved stay,
    /// and their titles are not read or saved a second time.
    /// </summary>
    public void KeepSaved(IEnumerable<string> files)
    {
        var targets = Titles.SelectMany(t => t.AllTargets).ToHashSet(StringComparer.Ordinal);
        foreach (var file in files.Where(f => targets.Contains(f) && File.Exists(f))) MarkPlaced(file);
        CountEarlierEncodes();
    }

    internal void Replan(string root, IReadOnlyList<PlannedTitle> titles)
    {
        Root = root;
        Titles = titles;
    }

    /// <summary>True when the job was queued automatically after the disc was inserted.</summary>
    public bool Automatic { get; init; }

    public RipJobState State { get; internal set; } = RipJobState.Queued;

    /// <summary>Index into <see cref="Titles"/> of the title being read from the disc.</summary>
    public int CurrentIndex { get; internal set; }

    /// <summary>Reading progress over all of the job's titles, 0 to 1.</summary>
    public double Fraction { get; internal set; }

    /// <summary>Copy-to-library progress, 0 to 1. Only moves when a scratch folder is in use.</summary>
    public double WriteFraction { get; internal set; }

    public string? Step { get; internal set; }

    /// <summary>What the background work (the smaller copy) is doing, while the drive reads on.</summary>
    public string? BackgroundStep { get; internal set; }

    /// <summary>The smaller copy being made: which one, of how many, and how far it is (0 to 1).</summary>
    public (int Number, int Total, double Fraction)? Encode { get; internal set; }
    public string? Error { get; internal set; }
    public DateTimeOffset? StartedAt { get; internal set; }

    /// <summary>When the disc was finished with and the drive was free for the next one.</summary>
    public DateTimeOffset? DiscDoneAt { get; internal set; }

    public bool IsActive => State is RipJobState.Queued or RipJobState.Ripping or RipJobState.Writing;

    public IReadOnlyList<string> SavedFiles
    {
        get { lock (_saved) return _saved.ToList(); }
    }

    internal void AddSaved(string path)
    {
        lock (_saved)
            if (!_saved.Contains(path)) _saved.Add(path);
    }

    private readonly List<Integrity.VideoCheck> _damaged = new();

    /// <summary>Saved files whose check found skips or damage, by their library path.</summary>
    public IReadOnlyList<Integrity.VideoCheck> Damaged
    {
        get { lock (_damaged) return _damaged.ToList(); }
    }

    internal void AddDamaged(Integrity.VideoCheck check)
    {
        lock (_damaged)
        {
            _damaged.RemoveAll(c => c.Path == check.Path);
            _damaged.Add(check);
        }
    }

    /// <summary>Sectors makemkvcon could not read, by title id, for the titles read in this run.</summary>
    internal System.Collections.Concurrent.ConcurrentDictionary<int, int> ReadErrors { get; } = new();

    internal long TotalWeight => Math.Max(1, Titles.Sum(t => Math.Max(1, t.Title.SizeBytes)));

    internal void AddWritten(long weight) => Interlocked.Add(ref _writtenWeight, weight);

    internal long WrittenWeight => Interlocked.Read(ref _writtenWeight);

    private int _encodes;
    private int _encodesBefore;

    /// <summary>Counts the job's smaller copies as they start, for "smaller copy 2 of 6".</summary>
    internal int NextEncodeNumber() => Interlocked.Increment(ref _encodes) + _encodesBefore;

    /// <summary>
    /// After an interruption, counts the smaller copies saved before it, so numbering carries on from them.
    /// Only then: files saved in this run are already counted as their encodes start.
    /// </summary>
    internal void CountEarlierEncodes() =>
        _encodesBefore = Placed.Count(p => Titles.Any(t => t.Output.Encodes && t.BaseTargets.Contains(p)));

    /// <summary>Estimated time left on the disc, from progress so far.</summary>
    public TimeSpan? Remaining
    {
        get
        {
            if (StartedAt is not { } start || Fraction <= 0.01 || State != RipJobState.Ripping) return null;
            var elapsed = DateTimeOffset.UtcNow - start;
            return TimeSpan.FromSeconds(elapsed.TotalSeconds * (1 - Fraction) / Fraction);
        }
    }

    /// <summary>Space the finished files need: the sizes makemkvcon reported, plus 2%.</summary>
    public long RequiredBytes => (long)(Titles.Sum(t => t.Title.SizeBytes) * 1.02);
}

/// <summary>How the queue shares drives, rips and disk writes. Read each time a job starts, so Settings changes apply.</summary>
public sealed class RipQueueOptions
{
    /// <summary>Most discs read at once. 0 means one per drive, with no other limit.</summary>
    public Func<int> MaxParallelRips { get; init; } = () => 0;

    /// <summary>
    /// A fast local folder, such as an SSD, that makemkvcon writes to. Finished titles are then copied to
    /// the library in the background, so a slow NAS never holds up the drive. Null or empty: write to the library directly.
    /// </summary>
    public Func<string?> ScratchFolder { get; init; } = () => null;

    /// <summary>Most files copied from the scratch folder to the library at once.</summary>
    public int MaxParallelWrites { get; init; } = 2;

    /// <summary>
    /// Least time between starting two makemkvcon processes. Each one probes the drives as it starts,
    /// so starting them a little apart keeps one from disturbing another drive's first reads.
    /// </summary>
    public TimeSpan StartGap { get; init; } = TimeSpan.FromSeconds(3);

    public Func<string, long?> FreeSpace { get; init; } = Storage.FreeSpace.GetAvailableBytes;

    /// <summary>Splits a title that holds several episodes (see <see cref="PlannedTitle.SplitTargets"/>).</summary>
    public IEpisodeSplitter? Splitter { get; init; }

    /// <summary>Makes the smaller copies (see <see cref="PlannedTitle.Output"/>).</summary>
    public Transcode.IVideoEncoder? Encoder { get; init; }

    /// <summary>Checks each saved file for skips and damage; null checks nothing.</summary>
    public Integrity.IVideoChecker? Checker { get; init; }

    /// <summary>Whether to run <see cref="Checker"/>, read each time a file is saved.</summary>
    public Func<bool> CheckFiles { get; init; } = () => true;

    /// <summary>Where the checks are kept, so the Library can show damaged files.</summary>
    public Integrity.VideoCheckStore? CheckStore { get; init; }
}

/// <summary>
/// Runs rip jobs with one worker per drive: each drive reads one disc at a time, and different drives read
/// in parallel, up to <see cref="RipQueueOptions.MaxParallelRips"/>. Each title is written to a hidden temp
/// folder (in the scratch folder or the library root), then moved to its final name, so a media server never
/// scans a half-written file. With a scratch folder, copies to the library run in the background while the
/// drive moves on to the next disc.
/// </summary>
public sealed partial class RipQueue : IAsyncDisposable
{
    public const string PartialFolderName = ".rewind-partial";
    private const int EXDEV = 18;

    private readonly IDiscRipper _ripper;
    private readonly RipQueueOptions _options;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<RipJob> _jobs = new();
    private readonly HashSet<string> _busyDevices = new(StringComparer.Ordinal);
    private readonly HashSet<Task> _running = new();
    private readonly SemaphoreSlim _writeSlots;

    /// <summary>mkvmerge splits at once, across all drives: each reads and writes a whole title.</summary>
    private readonly SemaphoreSlim _splitSlots = new(2);

    /// <summary>File checks at once, across all drives: each decodes a whole file.</summary>
    private readonly SemaphoreSlim _checkSlots = new(2);

    /// <summary>HandBrakeCLI encodes at once, across all drives.</summary>
    private readonly SemaphoreSlim _encodeSlots = new(1);
    private readonly SemaphoreSlim _launchGate = new(1, 1);
    private readonly object _gate = new();
    private DateTimeOffset _lastLaunch = DateTimeOffset.MinValue;
    private int _ripping;
    private bool _disposed;

    public RipQueue(IDiscRipper ripper, RipQueueOptions? options = null)
    {
        _ripper = ripper;
        _options = options ?? new RipQueueOptions();
        _writeSlots = new SemaphoreSlim(Math.Max(1, _options.MaxParallelWrites));
    }

    /// <summary>Raised on a background thread whenever a job's state or progress changes.</summary>
    public event Action<RipJob>? JobChanged;

    /// <summary>
    /// Raised on a background thread when a job is finished with its disc, whether or not the rip worked,
    /// so the drive can be ejected and the next disc inserted. Copies to the library may still be running.
    /// </summary>
    public event Action<RipJob>? DiscFinished;

    public IReadOnlyList<RipJob> Jobs
    {
        get { lock (_gate) return _jobs.ToList(); }
    }

    /// <summary>Drives with a job reading their disc now.</summary>
    public bool IsDriveBusy(string device)
    {
        lock (_gate) return _busyDevices.Contains(device);
    }

    /// <summary>Problems that would make the job fail; an empty list means it can start.</summary>
    public static IReadOnlyList<string> Preflight(RipJob job, Func<string, long?>? freeSpace = null, string? scratchFolder = null)
    {
        var problems = new List<string>();
        if (job.Titles.Count == 0) problems.Add("Check at least one title.");

        // A held job's names are only suggestions; they are checked when they are approved.
        var targets = job.HoldForReview ? [] : job.Titles.SelectMany(t => t.AllTargets).ToList();
        var dupes = targets.GroupBy(t => t, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key);
        problems.AddRange(dupes.Select(d => $"Two titles would be saved as {d}."));
        problems.AddRange(targets.Where(t => File.Exists(t) && !job.IsPlaced(t)).Select(t => $"{t} already exists."));

        freeSpace ??= FreeSpace.GetAvailableBytes;
        if (freeSpace(job.Root) is { } f && f < job.RequiredBytes)
            problems.Add($"Not enough space in {job.Root}: needs {FreeSpace.Format(job.RequiredBytes)}, {FreeSpace.Format(f)} free.");
        // Ripping both: the lossless copies go to their own library folder, often on the same NAS share.
        foreach (var lossless in job.Titles.Select(t => t.Output.LosslessRoot).OfType<string>().Distinct(StringComparer.Ordinal))
            if (freeSpace(lossless) is { } l && l < job.RequiredBytes)
                problems.Add($"Not enough space in {lossless}: needs {FreeSpace.Format(job.RequiredBytes)}, {FreeSpace.Format(l)} free.");
        if (!string.IsNullOrWhiteSpace(scratchFolder) && freeSpace(scratchFolder) is { } s && s < job.RequiredBytes)
            problems.Add($"Not enough space in the scratch folder {scratchFolder}: needs {FreeSpace.Format(job.RequiredBytes)}, {FreeSpace.Format(s)} free.");
        return problems;
    }

    /// <summary>
    /// Preflight with this queue's scratch folder and free-space check, plus files that a queued or running
    /// job will already save (such as a second copy of the same disc in another drive).
    /// </summary>
    public IReadOnlyList<string> Check(RipJob job)
    {
        var problems = Preflight(job, _options.FreeSpace, Scratch()).ToList();
        HashSet<string> taken;
        lock (_gate)
            taken = _jobs.Where(j => j != job && j.IsActive && !(j.HoldForReview && j.State is RipJobState.Queued or RipJobState.Ripping)).SelectMany(j => j.Titles.SelectMany(t => t.AllTargets)).ToHashSet(StringComparer.Ordinal);
        problems.AddRange(job.Titles.SelectMany(t => t.AllTargets).Where(taken.Contains).Select(t => $"Another disc in the queue is being saved as {t}."));
        return problems;
    }

    public void Enqueue(RipJob job)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _jobs.Add(job);
        }
        JobChanged?.Invoke(job);
        Pump();
    }

    public void Cancel(RipJob job)
    {
        bool wasQueued;
        lock (_gate)
        {
            wasQueued = job.State == RipJobState.Queued;
            if (wasQueued) job.State = RipJobState.Cancelled;
        }
        job.Cancellation.Cancel();
        if (wasQueued)
        {
            job.Step = "Cancelled";
            JobChanged?.Invoke(job);
        }
    }

    /// <summary>Raised with the jobs <see cref="ClearFinished"/> took off the list.</summary>
    public event Action<IReadOnlyList<RipJob>>? JobsCleared;

    /// <summary>Removes saved, failed and cancelled jobs from <see cref="Jobs"/>. Discs waiting for review, or that can resume, stay.</summary>
    public void ClearFinished()
    {
        List<RipJob> cleared;
        lock (_gate)
        {
            cleared = _jobs.Where(j => j.State is RipJobState.Done or RipJobState.Failed or RipJobState.Cancelled && !j.CanResume).ToList();
            _jobs.RemoveAll(cleared.Contains);
        }
        if (cleared.Count > 0) JobsCleared?.Invoke(cleared);
    }

    /// <summary>
    /// Saves a held job's files under the approved names: <paramref name="titles"/> may name only some of
    /// the read titles (the rest are dropped) and a different library root. Split, encode and copy run in
    /// the background as for any rip. Returns problems (such as a file that exists) and then saves nothing.
    /// </summary>
    public IReadOnlyList<string> Approve(RipJob job, string root, IReadOnlyList<PlannedTitle> titles)
    {
        if (job.State != RipJobState.AwaitingReview) return ["This disc is not waiting for review."];
        if (titles.Count == 0) return ["Choose at least one title to save, or discard the disc."];
        var missing = titles.Where(t => !job.HeldFiles.ContainsKey(t.Title.Id)).Select(t => t.Title.Id).ToList();
        if (missing.Count > 0) return [$"Title {missing[0]} was not read from this disc."];

        // Saved before an interruption, and its read file is gone: it can't be saved again under another name.
        var renamed = titles.Where(t => !File.Exists(job.HeldFiles[t.Title.Id])).SelectMany(t => t.AllTargets)
            .Where(t => !job.IsPlaced(t) && !File.Exists(t)).ToList();
        if (renamed.Count > 0 && job.Placed.Count > 0)
            return [$"{Path.GetFileName(renamed[0])} was already saved under another name before the interruption. Put its earlier name back here, then rename the saved file in the library."];

        var check = new RipJob(job.Device, job.DiscName, root, titles) { Id = job.Id };
        foreach (var placed in job.Placed) check.MarkPlaced(placed);
        // Free space was checked before the disc was read; the files already take their room.
        var problems = Preflight(check, _ => null).ToList();
        lock (_gate)
        {
            var taken = _jobs.Where(j => j != job && j.IsActive).SelectMany(j => j.Titles.SelectMany(t => t.AllTargets)).ToHashSet(StringComparer.Ordinal);
            problems.AddRange(titles.SelectMany(t => t.AllTargets).Where(taken.Contains).Select(t => $"Another disc in the queue is being saved as {t}."));
            if (problems.Count > 0) return problems;
            job.Replan(root, titles);
            job.State = RipJobState.Writing;
            job.Step = "Saving";
            // Approved: from now on an interruption carries on with these names instead of asking again.
            job.ResumeFolder = job.HeldFolder;
            job.PrepareToResume();
            ResumeStore.Save(job);
            Run(job, SaveHeldAsync);
        }
        JobChanged?.Invoke(job);
        return [];
    }

    /// <summary>Saves a held job's changed <see cref="RipJob.ReviewData"/> beside its files.</summary>
    public static void SaveReviewData(RipJob job) => HeldJobStore.Update(job);

    /// <summary>
    /// Carries on with a stopped or failed job from the first file not yet saved, without the disc.
    /// Returns problems (such as a file that exists) and then starts nothing.
    /// </summary>
    public IReadOnlyList<string> Resume(RipJob job)
    {
        lock (_gate)
        {
            if (_disposed || !job.CanResume) return ["This disc can't be resumed."];
            var problems = Preflight(job, _ => null).ToList();
            var taken = _jobs.Where(j => j != job && j.IsActive).SelectMany(j => j.Titles.SelectMany(t => t.AllTargets)).ToHashSet(StringComparer.Ordinal);
            problems.AddRange(job.Titles.SelectMany(t => t.AllTargets).Where(taken.Contains).Select(t => $"Another disc in the queue is being saved as {t}."));
            if (problems.Count > 0) return problems;
            StartResume(job);
        }
        JobChanged?.Invoke(job);
        return [];
    }

    /// <summary>Runs a job from its read files. Call with <see cref="_gate"/> held.</summary>
    private void StartResume(RipJob job)
    {
        job.PrepareToResume();
        job.HeldFolder = job.ResumeFolder;
        job.State = RipJobState.Writing;
        job.Step = "Carrying on after an interruption";
        ResumeStore.Save(job);
        Run(job, SaveHeldAsync);
    }

    /// <summary>Runs a job in the background, after any earlier run of it has ended. Call with <see cref="_gate"/> held.</summary>
    private void Run(RipJob job, Func<RipJob, Task> work)
    {
        var before = job.Work;
        Task? task = null;
        task = Task.Run(async () =>
        {
            try
            {
                await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                await work(job).ConfigureAwait(false);
            }
            finally { lock (_gate) _running.Remove(task!); }
        });
        job.Work = task;
        _running.Add(task);
    }

    /// <summary>Deletes the read files of a job that is held, or that could be resumed.</summary>
    public void Discard(RipJob job)
    {
        string? folder;
        lock (_gate)
        {
            if (job.State != RipJobState.AwaitingReview && !job.CanResume) return;
            folder = job.ResumeFolder ?? job.HeldFolder;
            job.ResumeFolder = null;
            job.State = RipJobState.Cancelled;
            job.Step = "Discarded";
        }
        if (folder is { } dir)
        {
            TryDelete(dir);
            TryDeleteIfEmpty(Path.GetDirectoryName(dir)!);
        }
        JobChanged?.Invoke(job);
    }

    /// <summary>
    /// Finds discs that were read and held for review before REWIND last closed, in the hidden partial
    /// folders of these library roots and the scratch folder, and lists them again.
    /// </summary>
    public IReadOnlyList<RipJob> RestoreHeld(IEnumerable<string> roots)
    {
        var folders = roots.Append(Scratch() ?? string.Empty).Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => Path.Combine(r, PartialFolderName)).Distinct(StringComparer.Ordinal);
        var restored = new List<RipJob>();
        foreach (var job in folders.SelectMany(HeldJobStore.Load))
        {
            lock (_gate)
            {
                if (_jobs.Any(j => j.Id == job.Id)) continue;
                _jobs.Add(job);
            }
            restored.Add(job);
            JobChanged?.Invoke(job);
        }
        return restored;
    }

    /// <summary>
    /// Finds jobs that were saving files (splitting, encoding or copying) when REWIND was closed or
    /// interrupted, and carries on with them from the first file not yet saved. The disc isn't needed.
    /// Jobs stopped by hand are listed too, but wait for <see cref="Resume"/>.
    /// </summary>
    /// <returns>The jobs that carry on.</returns>
    public IReadOnlyList<RipJob> ResumeInterrupted(IEnumerable<string> roots)
    {
        var folders = roots.Append(Scratch() ?? string.Empty).Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => Path.Combine(r, PartialFolderName)).Distinct(StringComparer.Ordinal);
        var resumed = new List<RipJob>();
        foreach (var job in folders.SelectMany(ResumeStore.Load))
        {
            lock (_gate)
            {
                if (_disposed || _jobs.Any(j => j.Id == job.Id)) continue;
                _jobs.Add(job);
                if (!job.Stopped)
                {
                    StartResume(job);
                    resumed.Add(job);
                }
            }
            JobChanged?.Invoke(job);
        }
        return resumed;
    }

    private async Task SaveHeldAsync(RipJob job)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(job.Cancellation.Token, _stop.Token);
        var ct = linked.Token;
        var libraryPartial = Path.Combine(job.Root, PartialFolderName, job.Id + "-save");
        try
        {
            var writes = new List<Task>();
            foreach (var planned in job.Titles)
            {
                if (!job.HeldFiles.TryGetValue(planned.Title.Id, out var file) || !File.Exists(file))
                {
                    // Finished before the interruption (perhaps just before it could be noted).
                    foreach (var done in planned.AllTargets)
                    {
                        if (!job.IsPlaced(done) && !File.Exists(done))
                            throw new RipFailedException($"The read file for {Path.GetFileName(done)} is gone. Delete this rip's files and rip the disc again.");
                        job.AddSaved(done);
                    }
                    job.AddWritten(Math.Max(1, planned.Title.SizeBytes));
                    continue;
                }
                // Files waiting in the library's own partial folder are moved; anywhere else (the scratch
                // folder, or another library root) they are copied, as from a scratch folder.
                var inRoot = Path.GetFullPath(file).StartsWith(Path.GetFullPath(Path.Combine(job.Root, PartialFolderName)) + Path.DirectorySeparatorChar, StringComparison.Ordinal);
                writes.Add(FinishTitleAsync(job, planned, file, Path.GetDirectoryName(file)!, Math.Max(1, planned.Title.SizeBytes),
                    fromScratch: !inRoot, libraryPartial, ct));
            }
            job.Step = job.Titles.Any(t => t.SplitTargets is { Count: > 1 }) ? "Splitting and saving episodes" : "Saving to the library";
            JobChanged?.Invoke(job);
            await Task.WhenAll(writes).ConfigureAwait(false);
            job.WriteFraction = 1;
            job.ResumeFolder = null;
            job.State = RipJobState.Done;
            job.Step = SavedStep(job);
            if (job.HeldFolder is { } dir)
            {
                TryDelete(dir);
                TryDeleteIfEmpty(Path.GetDirectoryName(dir)!);
            }
        }
        catch (OperationCanceledException)
        {
            StopKeepingFiles(job);
        }
        catch (Exception ex) when (!job.HoldForReview)
        {
            FailKeepingFiles(job, ex);
        }
        catch (Exception ex)
        {
            // The read files stay where they are, so the disc can be approved again, perhaps under other names.
            ResumeStore.Forget(job);
            job.ResumeFolder = null;
            try { HeldJobStore.Save(job); }
            catch (Exception save) when (save is IOException or UnauthorizedAccessException) { }
            job.State = RipJobState.AwaitingReview;
            job.Error = ex.Message;
            job.Step = "Could not save: " + ex.Message;
        }
        finally
        {
            TryDelete(libraryPartial);
            TryDeleteIfEmpty(Path.GetDirectoryName(libraryPartial)!);
            JobChanged?.Invoke(job);
        }
    }

    /// <summary>
    /// The disc is read but the work was cancelled, and the read files stay. Stopped by hand, it waits for
    /// <see cref="Resume"/>; when REWIND is closing, it carries on at the next start.
    /// </summary>
    private void StopKeepingFiles(RipJob job)
    {
        if (job.Cancellation.IsCancellationRequested)
        {
            job.Stopped = true;
            ResumeStore.Save(job);
        }
        job.Step = "Stopped";
        job.State = RipJobState.Cancelled;
    }

    /// <summary>The disc is read but a file could not be saved. The read files stay, to try again.</summary>
    private static void FailKeepingFiles(RipJob job, Exception ex)
    {
        job.Error = ex.Message + " The read files are kept: press Resume to try again. REWIND also tries again when it next starts.";
        job.State = RipJobState.Failed;
    }

    /// <summary>"Saved 5 episodes · smaller copies (HEVC)": how many files, and which kind, so a finished job says what it made.</summary>
    public static string SavedStep(RipJob job)
    {
        // Counted once per title or episode: with Both, each has a smaller and a lossless file.
        var files = job.Titles.Sum(t => t.BaseTargets.Count);
        var count = files == job.Titles.Count ? $"Saved {files} title(s)" : $"Saved {files} episodes";
        var step = count + " · " + DescribeOutput(job.Titles.Select(t => t.Output.Mode));
        var damaged = job.Damaged.Count;
        if (damaged > 0) step += damaged == 1 ? " · 1 file skips or is damaged" : $" · {damaged} files skip or are damaged";
        return step;
    }

    /// <summary>
    /// "S01E03 skips at 12:31 (5 s missing). …": what the checks found in the job's saved files, with what to
    /// do about it; null when nothing was found.
    /// </summary>
    public static string? DamageNote(RipJob job)
    {
        var damaged = job.Damaged;
        if (damaged.Count == 0) return null;
        var lines = damaged.Select(c => $"{Path.GetFileNameWithoutExtension(c.Path)}: {c.Summary}.").ToList();
        lines.Add(damaged.Any(c => c.FromDisc)
            ? "The drive couldn't read part of the disc. Clean it and rip it again, or make a clean copy with Repair on the Library page."
            : "Make a clean copy with Repair on the Library page.");
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>What a set of titles is saved as, in a few words.</summary>
    public static string DescribeOutput(IEnumerable<Transcode.RipOutput> modes)
    {
        var distinct = modes.Distinct().ToList();
        if (distinct.Count != 1) return "mixed";
        return distinct[0] switch
        {
            Transcode.RipOutput.Smaller => "smaller copies (HEVC)",
            Transcode.RipOutput.Both => "smaller copies (HEVC) and lossless",
            _ => "lossless",
        };
    }

    /// <summary>Starts every queued job whose drive is free, oldest first, within the parallel limit.</summary>
    private void Pump()
    {
        var started = new List<RipJob>();
        lock (_gate)
        {
            if (_disposed) return;
            var max = _options.MaxParallelRips();
            foreach (var job in _jobs)
            {
                if (job.State != RipJobState.Queued) continue;
                if (max > 0 && _ripping >= max) break;
                if (!_busyDevices.Add(job.Device)) continue;
                _ripping++;
                job.State = RipJobState.Ripping;
                job.StartedAt = DateTimeOffset.UtcNow;
                started.Add(job);
            }

            foreach (var job in started) Run(job, RunJobAsync);
        }
        foreach (var job in started) JobChanged?.Invoke(job);
    }

    private string? Scratch() => _options.ScratchFolder() is { Length: > 0 } s && !string.IsNullOrWhiteSpace(s) ? s : null;

    private async Task RunJobAsync(RipJob job)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(job.Cancellation.Token, _stop.Token);
        var ct = linked.Token;
        var scratch = Scratch();
        var libraryPartial = Path.Combine(job.Root, PartialFolderName, job.Id);
        var ripPartial = scratch is null ? libraryPartial : Path.Combine(scratch, PartialFolderName, job.Id);
        var writes = new List<Task>();
        var discReleased = false;
        var held = new Dictionary<int, string>();
        var keepFiles = false;

        try
        {
            var problems = Preflight(job, _options.FreeSpace, scratch);
            if (problems.Count > 0) throw new RipFailedException(string.Join(' ', problems));

            var totalWeight = job.TotalWeight;
            long doneWeight = 0;
            for (var i = 0; i < job.Titles.Count; i++)
            {
                var planned = job.Titles[i];
                var weight = Math.Max(1, planned.Title.SizeBytes);
                job.CurrentIndex = i;
                if (!job.HoldForReview && planned.AllTargets.All(job.IsPlaced))
                {
                    foreach (var done in planned.AllTargets) job.AddSaved(done);
                    job.AddWritten(weight);
                    doneWeight += weight;
                    job.Fraction = (double)doneWeight / totalWeight;
                    continue;
                }
                var titleDir = Path.Combine(ripPartial, planned.Title.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));

                // Reported synchronously on makemkvcon's output thread, so updates stay in order.
                var direct = new SyncProgress(p =>
                {
                    if (p.ReadErrors > 0) job.ReadErrors[planned.Title.Id] = p.ReadErrors;
                    job.Fraction = (doneWeight + p.Fraction * weight) / totalWeight;
                    job.Step = p.Step;
                    JobChanged?.Invoke(job);
                });

                await WaitForLaunchSlotAsync(ct).ConfigureAwait(false);
                var file = await _ripper.RipTitleAsync(job.Device, planned.Title.Id, titleDir, direct, ct).ConfigureAwait(false);

                held[planned.Title.Id] = file;
                if (!job.HoldForReview)
                    // The drive goes straight on to the next title; splitting and saving this one happen in the background.
                    writes.Add(FinishTitleAsync(job, planned, file, titleDir, weight, scratch is not null, libraryPartial, ct));

                doneWeight += weight;
                job.Fraction = (double)doneWeight / totalWeight;
                JobChanged?.Invoke(job);
            }

            if (job.HoldForReview)
            {
                job.HeldFiles = held;
                job.HeldFolder = ripPartial;
                job.Step = "Waiting for you to check the names";
                HeldJobStore.Save(job);
                keepFiles = true;
                ReleaseDisc(job, RipJobState.AwaitingReview);
                discReleased = true;
                return;
            }

            // From here the disc isn't needed: note the read files, so an interruption can carry on from them.
            job.HeldFiles = held;
            job.ResumeFolder = ripPartial;
            ResumeStore.Save(job);
            ReleaseDisc(job, RipJobState.Writing);
            discReleased = true;

            if (writes.Count > 0)
            {
                job.Step = job.Titles.Any(t => t.SplitTargets is { Count: > 1 }) ? "Splitting and saving episodes" : "Copying to the library";
                JobChanged?.Invoke(job);
                await Task.WhenAll(writes).ConfigureAwait(false);
            }

            job.WriteFraction = 1;
            job.ResumeFolder = null;
            job.State = RipJobState.Done;
            job.Step = SavedStep(job);
        }
        catch (OperationCanceledException) when (discReleased)
        {
            keepFiles = true;
            StopKeepingFiles(job);
        }
        catch (OperationCanceledException)
        {
            job.State = RipJobState.Cancelled;
            job.Step = "Cancelled";
        }
        catch (Exception ex) when (discReleased)
        {
            // Reading the disc again takes far longer than trying the encode or copy again.
            keepFiles = true;
            FailKeepingFiles(job, ex);
        }
        catch (Exception ex)
        {
            job.State = RipJobState.Failed;
            job.Error = ex.Message;
        }
        finally
        {
            if (!discReleased)
            {
                // A failed rip may leave copies running; let them stop before the temp folders go.
                job.Cancellation.Cancel();
                try { await Task.WhenAll(writes).ConfigureAwait(false); }
                catch (Exception) { }
                ReleaseDisc(job, job.State);
            }
            // A held job's files stay for review (it may already be being approved, so its state can't tell).
            if (!keepFiles)
            {
                TryDelete(ripPartial);
                TryDeleteIfEmpty(Path.GetDirectoryName(ripPartial)!);
            }
            if (scratch is not null)
            {
                TryDelete(libraryPartial);
                TryDeleteIfEmpty(Path.GetDirectoryName(libraryPartial)!);
            }
            JobChanged?.Invoke(job);
        }
    }

    /// <summary>Frees the job's drive, tells listeners the disc is done, and starts the next job.</summary>
    private void ReleaseDisc(RipJob job, RipJobState state)
    {
        lock (_gate)
        {
            if (!_busyDevices.Remove(job.Device)) return;
            _ripping--;
            job.State = state;
            job.DiscDoneAt = DateTimeOffset.UtcNow;
        }
        DiscFinished?.Invoke(job);
        JobChanged?.Invoke(job);
        Pump();
    }

    /// <summary>
    /// Saves one ripped title: splits it into episodes when it holds several, then moves each file into
    /// place (or copies it from the scratch folder). Runs while the drive reads the next title, so the
    /// disc is read once, front to back, and never by two processes at once.
    /// </summary>
    private async Task FinishTitleAsync(RipJob job, PlannedTitle planned, string file, string titleDir, long weight,
        bool fromScratch, string libraryPartial, CancellationToken ct)
    {
        IReadOnlyList<(string File, string Target)> outputs = [(file, planned.TargetPath)];
        if (planned.SplitTargets is { Count: > 1 } split)
        {
            var splitter = _options.Splitter ?? throw new RipFailedException("This title is set to be split into episodes, but no splitter is set up.");
            await _splitSlots.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // The read file is kept until every episode is saved, so an interruption can split it again.
                var parts = await splitter.SplitAsync(file, split.Count, Path.Combine(titleDir, "split"), ct).ConfigureAwait(false);
                outputs = parts.Zip(split).ToList();
            }
            finally
            {
                _splitSlots.Release();
            }
        }

        var partWeight = Math.Max(1, weight / outputs.Count);
        var copies = new List<Task>();
        var sources = new List<string>();
        for (var p = 0; p < outputs.Count; p++)
        {
            var (output, baseTarget) = outputs[p];
            var files = planned.Output.Files(baseTarget);
            var fileWeight = Math.Max(1, partWeight / files.Count);
            var source = output;
            sources.Add(source);

            // Saved before an interruption: not made again.
            foreach (var done in files.Where(f => job.IsPlaced(f.Path)))
            {
                job.AddSaved(done.Path);
                job.AddWritten(fileWeight);
            }
            files = files.Where(f => !job.IsPlaced(f.Path)).ToList();

            // The read file is checked once, before the smaller copy is made from it: its findings go with
            // the lossless copy, and tell a damaged disc from a damaged encode.
            var sourceCheck = files.Count > 0
                ? await CheckAsync(job, output, baseTarget, outputs.Count == 1 ? planned.Title.Duration : null,
                    job.ReadErrors.GetValueOrDefault(planned.Title.Id), ct).ConfigureAwait(false)
                : null;

            var smallerPlaced = Task.CompletedTask;
            if (files.FirstOrDefault(f => f.Encoded) is { } encoded)
            {
                var encodedTemp = Path.Combine(titleDir, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"smaller-{p}.mkv"));
                try
                {
                    await EncodeAsync(job, output, encodedTemp, planned.Output.Source, ct).ConfigureAwait(false);
                }
                catch
                {
                    // Let copies under way end first, so a resumed job doesn't meet them.
                    await Task.WhenAll(copies).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    throw;
                }
                var smallerCheck = await CheckAsync(job, encodedTemp, encoded.Path, sourceCheck?.Duration, 0, ct).ConfigureAwait(false);
                if (smallerCheck is not null && sourceCheck is not null && !sourceCheck.IsClean)
                    // The damage came with the source; say so, rather than blame the encode.
                    smallerCheck = smallerCheck with { Problems = [.. sourceCheck.Problems.Where(x => x.Kind == Integrity.ProblemKind.ReadErrors), .. smallerCheck.Problems] };
                copies.Add(smallerPlaced = PlaceAsync(encodedTemp, encoded.Path, $"{planned.Title.Id}-{p}-smaller.mkv", smallerCheck));
            }
            if (files.FirstOrDefault(f => !f.Encoded) is { } lossless)
                copies.Add(PlaceLosslessAsync(source, lossless.Path, $"{planned.Title.Id}-{p}.mkv", smallerPlaced, sourceCheck));

            // Placing the lossless copy takes the read file away, so the smaller copy made from it goes first:
            // an interruption in between could not make it again.
            async Task PlaceLosslessAsync(string from, string target, string tempName, Task smaller, Integrity.VideoCheck? check)
            {
                await smaller.ConfigureAwait(false);
                await PlaceAsync(from, target, tempName, check).ConfigureAwait(false);
            }

            async Task PlaceAsync(string from, string target, string tempName, Integrity.VideoCheck? check)
            {
                if (!fromScratch)
                {
                    MoveIntoPlace(from, target);
                    job.AddSaved(target);
                    job.AddWritten(fileWeight);
                    job.WriteFraction = (double)job.WrittenWeight / job.TotalWeight;
                }
                else
                {
                    // Adds the file to the job's saved list and progress itself.
                    await WriteAsync(job, from, target, tempName, fileWeight, libraryPartial, ct).ConfigureAwait(false);
                }
                WriteSidecar(planned, baseTarget, target);
                if (check is not null)
                {
                    _options.CheckStore?.Save(target, check);
                    if (!check.IsClean) job.AddDamaged(check with { Path = target });
                }
                job.MarkPlaced(target);
                ResumeStore.Save(job);
                JobChanged?.Invoke(job);
            }
        }
        await Task.WhenAll(copies).ConfigureAwait(false);
        // Every file of this title is saved: the read files can go (a lossless copy was moved already).
        foreach (var source in sources.Append(file)) TryDeleteFile(source);
    }

    /// <summary>Writes the episode's NFO, if it has one, beside the saved file (replacing an older one).</summary>
    private static void WriteSidecar(PlannedTitle planned, string baseTarget, string saved)
    {
        if (planned.Sidecars?.GetValueOrDefault(baseTarget) is { } sidecar)
            File.WriteAllText(Path.ChangeExtension(saved, ".nfo"), sidecar.Content);
    }

    /// <summary>
    /// Checks one file for skips and damage before it is saved (see <see cref="Integrity.VideoChecker"/>).
    /// A damaged file is still saved, and marked: reading the disc again takes far longer than a look at
    /// the file, and some damage can't be told from a real cut. Null when checks are off or can't run.
    /// </summary>
    private async Task<Integrity.VideoCheck?> CheckAsync(RipJob job, string file, string target, TimeSpan? expected, int readErrors, CancellationToken ct)
    {
        if (_options.Checker is not { } checker || !_options.CheckFiles()) return null;
        var name = Path.GetFileNameWithoutExtension(target);
        await _checkSlots.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            job.BackgroundStep = $"Checking {name} for skips";
            JobChanged?.Invoke(job);
            var lastReport = DateTimeOffset.MinValue;
            var check = await checker.CheckAsync(file, expected, new FractionProgress(f =>
            {
                if (DateTimeOffset.UtcNow - lastReport < TimeSpan.FromSeconds(1)) return;
                lastReport = DateTimeOffset.UtcNow;
                job.BackgroundStep = $"Checking {name} for skips · {f * 100:0}%";
                JobChanged?.Invoke(job);
            }), ct).ConfigureAwait(false);
            if (readErrors > 0)
                check = check.With(new Integrity.VideoProblem(Integrity.ProblemKind.ReadErrors,
                    readErrors == 1 ? "1 spot on the disc could not be read" : $"{readErrors} spots on the disc could not be read"));
            return check;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A check that can't run (no ffprobe, say) never stops the file being saved.
            return null;
        }
        finally
        {
            _checkSlots.Release();
            job.BackgroundStep = null;
            JobChanged?.Invoke(job);
        }
    }

    /// <summary>
    /// Makes the smaller copy, one encode at a time across all drives: x265 uses every CPU core, so two at
    /// once would each go half as fast. The drive keeps reading meanwhile.
    /// </summary>
    private async Task EncodeAsync(RipJob job, string input, string output, Discs.DiscType source, CancellationToken ct)
    {
        var encoder = _options.Encoder ?? throw new RipFailedException("A smaller copy was asked for, but no encoder is set up.");
        // "2 of 6": the bar below shows the whole disc, the percentage only this file.
        var total = job.Titles.Where(t => t.Output.Encodes).Sum(t => t.BaseTargets.Count);
        var label = Path.GetFileNameWithoutExtension(input);
        job.BackgroundStep = "Waiting to make the smaller copy";
        JobChanged?.Invoke(job);
        await _encodeSlots.WaitAsync(ct).ConfigureAwait(false);
        var number = job.NextEncodeNumber();
        job.Encode = (number, total, 0);
        try
        {
            var lastReport = DateTimeOffset.MinValue;
            var progress = new FractionProgress(f =>
            {
                if (DateTimeOffset.UtcNow - lastReport < TimeSpan.FromSeconds(1)) return;
                lastReport = DateTimeOffset.UtcNow;
                job.Encode = (number, total, f);
                job.BackgroundStep = $"Making smaller copy {number} of {total} (HEVC) · {f * 100:0}%";
                JobChanged?.Invoke(job);
            });
            await encoder.EncodeAsync(input, output, source, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            _encodeSlots.Release();
            job.BackgroundStep = null;
            job.Encode = null;
            JobChanged?.Invoke(job);
        }
    }

    /// <summary>How much a library copy writes before it waits for that part to reach the disk.</summary>
    internal const long SyncEvery = 256L << 20;

    /// <summary>Copies one finished title from the scratch folder to the library, then renames it into place.</summary>
    private async Task WriteAsync(RipJob job, string source, string target, string tempName, long weight, string libraryPartial, CancellationToken ct)
    {
        await _writeSlots.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var temp = Path.Combine(libraryPartial, tempName);
            Directory.CreateDirectory(libraryPartial);

            if (!TryRename(source, temp))
            {
                var length = Math.Max(1, new FileInfo(source).Length);
                long copied = 0;
                await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous))
                {
                    var buffer = new byte[4 << 20];
                    int read;
                    var lastReport = DateTimeOffset.MinValue;
                    long unsynced = 0;
                    while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        copied += read;
                        unsynced += read;
                        // Push the file out every so often. Otherwise Linux gathers gigabytes of unwritten
                        // data in memory while a slow NAS or USB disk catches up, and then makes every
                        // program that writes anything wait, which looks like the whole PC freezing.
                        if (unsynced >= SyncEvery)
                        {
                            unsynced = 0;
                            await Task.Run(() => output.Flush(flushToDisk: true), ct).ConfigureAwait(false);
                        }
                        if (DateTimeOffset.UtcNow - lastReport > TimeSpan.FromMilliseconds(250))
                        {
                            lastReport = DateTimeOffset.UtcNow;
                            job.WriteFraction = (job.WrittenWeight + (double)copied / length * weight) / job.TotalWeight;
                            JobChanged?.Invoke(job);
                        }
                    }
                    await output.FlushAsync(ct).ConfigureAwait(false);
                }
                File.Delete(source);
            }

            MoveIntoPlace(temp, target);
            job.AddSaved(target);
            job.AddWritten(weight);
            job.WriteFraction = (double)job.WrittenWeight / job.TotalWeight;
            JobChanged?.Invoke(job);
        }
        finally
        {
            _writeSlots.Release();
        }
    }

    private async Task WaitForLaunchSlotAsync(CancellationToken ct)
    {
        if (_options.StartGap <= TimeSpan.Zero) return;
        await _launchGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var wait = _lastLaunch + _options.StartGap - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
            _lastLaunch = DateTimeOffset.UtcNow;
        }
        finally
        {
            _launchGate.Release();
        }
    }

    private static void MoveIntoPlace(string file, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(file, target, overwrite: false);
    }

    [LibraryImport("libc", EntryPoint = "rename", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Rename(string from, string to);

    /// <summary>Renames within one file system. False when the two paths are on different file systems.</summary>
    private static bool TryRename(string from, string to)
    {
        if (!OperatingSystem.IsLinux()) return false;
        try
        {
            if (Rename(from, to) == 0) return true;
            var errno = Marshal.GetLastPInvokeError();
            if (errno == EXDEV) return false;
            throw new IOException($"Could not move {from} to {to} (errno {errno}).");
        }
        catch (DllNotFoundException)
        {
            return false;
        }
    }

    private sealed class SyncProgress(Action<RipProgress> report) : IProgress<RipProgress>
    {
        public void Report(RipProgress value) => report(value);
    }

    private sealed class FractionProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    private static void TryDeleteFile(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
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
        Task[] running;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            running = _running.ToArray();
        }
        await _stop.CancelAsync().ConfigureAwait(false);
        try { await Task.WhenAll(running).ConfigureAwait(false); }
        catch (Exception) { }
        _stop.Dispose();
        _writeSlots.Dispose();
        _splitSlots.Dispose();
        _encodeSlots.Dispose();
        _launchGate.Dispose();
    }
}
