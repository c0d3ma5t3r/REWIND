using Rewind.Core.Discs;
using Rewind.Core.Ripping;

namespace Rewind.Core.Tests;

public class RipQueueTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rewind-queue-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static TitleInfo T(int id, long size = 100) => new(id, null, TimeSpan.FromMinutes(90), size, 0, null, null, []);

    [Fact]
    public async Task Saves_to_a_hidden_partial_folder_then_moves_to_the_final_name()
    {
        var ripper = new FakeRipper();
        await using var queue = new RipQueue(ripper, Fast());
        var target = Path.Combine(_root, "Movie (2010)", "Movie (2010).mkv");
        var job = new RipJob("/dev/sr0", "DISC", _root, [new PlannedTitle(T(0), target)]);
        var done = new TaskCompletionSource();
        queue.JobChanged += j => { if (j.State is RipJobState.Done or RipJobState.Failed) done.TrySetResult(); };

        queue.Enqueue(job);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(RipJobState.Done, job.State);
        Assert.True(File.Exists(target));
        Assert.Contains($"{Path.DirectorySeparatorChar}{RipQueue.PartialFolderName}{Path.DirectorySeparatorChar}", ripper.LastOutputDirectory);
        Assert.False(Directory.Exists(Path.Combine(_root, RipQueue.PartialFolderName)));
        Assert.Equal(1, job.Fraction);
    }

    [Fact]
    public void Preflight_reports_existing_files_duplicates_and_space()
    {
        Directory.CreateDirectory(_root);
        var existing = Path.Combine(_root, "exists.mkv");
        File.WriteAllText(existing, "x");
        var dup = Path.Combine(_root, "dup.mkv");
        var job = new RipJob("/dev/sr0", "DISC", _root,
            [new PlannedTitle(T(0, 1_000_000), existing), new PlannedTitle(T(1), dup), new PlannedTitle(T(2), dup)]);

        var problems = RipQueue.Preflight(job, _ => 10);

        Assert.Contains(problems, p => p.Contains("already exists"));
        Assert.Contains(problems, p => p.StartsWith("Two titles"));
        Assert.Contains(problems, p => p.StartsWith("Not enough space"));
    }

    private static RipQueueOptions Fast(int maxParallel = 0, string? scratch = null) => new()
    {
        MaxParallelRips = () => maxParallel,
        ScratchFolder = () => scratch,
        StartGap = TimeSpan.Zero,
        FreeSpace = _ => null,
    };

    private RipJob Job(string device, string name, int titles = 1) =>
        new(device, name, _root, Enumerable.Range(0, titles)
            .Select(i => new PlannedTitle(T(i), Path.Combine(_root, name, $"{name} {i}.mkv"))).ToList());

    private static Task WhenAll(RipQueue queue, params RipJob[] jobs)
    {
        var done = new TaskCompletionSource();
        queue.JobChanged += _ => { if (jobs.All(j => !j.IsActive)) done.TrySetResult(); };
        if (jobs.All(j => !j.IsActive)) done.TrySetResult();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Different_drives_rip_in_parallel_and_one_drive_rips_one_disc_at_a_time()
    {
        var ripper = new GatedRipper();
        await using var queue = new RipQueue(ripper, Fast());
        var a1 = Job("/dev/sr0", "A1");
        var a2 = Job("/dev/sr0", "A2");
        var b1 = Job("/dev/sr1", "B1");
        var all = WhenAll(queue, a1, a2, b1);

        queue.Enqueue(a1);
        queue.Enqueue(a2);
        queue.Enqueue(b1);
        await ripper.WaitForRunningAsync(2);

        Assert.Equal(RipJobState.Ripping, a1.State);
        Assert.Equal(RipJobState.Queued, a2.State);
        Assert.Equal(RipJobState.Ripping, b1.State);
        Assert.Equal(2, ripper.MaxConcurrent);

        ripper.ReleaseAll();
        await all;
        Assert.All(new[] { a1, a2, b1 }, j => Assert.Equal(RipJobState.Done, j.State));
        Assert.Equal(2, ripper.MaxConcurrent);
        Assert.True(a2.StartedAt >= a1.DiscDoneAt);
    }

    [Fact]
    public async Task The_parallel_limit_holds_back_other_drives()
    {
        var ripper = new GatedRipper();
        await using var queue = new RipQueue(ripper, Fast(maxParallel: 1));
        var a = Job("/dev/sr0", "A");
        var b = Job("/dev/sr1", "B");
        var all = WhenAll(queue, a, b);

        queue.Enqueue(a);
        queue.Enqueue(b);
        await ripper.WaitForRunningAsync(1);
        Assert.Equal(RipJobState.Queued, b.State);

        ripper.ReleaseAll();
        await all;
        Assert.Equal(1, ripper.MaxConcurrent);
        Assert.Equal(RipJobState.Done, b.State);
    }

    [Fact]
    public async Task With_a_scratch_folder_the_drive_is_freed_before_files_reach_the_library()
    {
        var scratch = Path.Combine(_root, "scratch");
        var ripper = new FakeRipper();
        await using var queue = new RipQueue(ripper, Fast(scratch: scratch));
        var job = Job("/dev/sr0", "Movie", titles: 2);
        var states = new List<RipJobState>();
        RipJobState? stateAtDiscDone = null;
        queue.DiscFinished += j => stateAtDiscDone = j.State;
        queue.JobChanged += j => { lock (states) states.Add(j.State); };
        var all = WhenAll(queue, job);

        queue.Enqueue(job);
        await all;

        Assert.Equal(RipJobState.Done, job.State);
        Assert.Equal(RipJobState.Writing, stateAtDiscDone);
        Assert.StartsWith(scratch, ripper.LastOutputDirectory);
        Assert.All(job.Titles, t => Assert.True(File.Exists(t.TargetPath)));
        Assert.Equal(2, job.SavedFiles.Count);
        Assert.Equal(1, job.WriteFraction);
        Assert.False(Directory.Exists(Path.Combine(scratch, RipQueue.PartialFolderName)));
        Assert.False(Directory.Exists(Path.Combine(_root, RipQueue.PartialFolderName)));
    }

    [Fact]
    public async Task A_failed_rip_frees_the_drive_and_reports_the_disc_finished()
    {
        var ripper = new FakeRipper { FailOn = "/dev/sr0" };
        await using var queue = new RipQueue(ripper, Fast());
        var bad = Job("/dev/sr0", "Bad");
        var next = Job("/dev/sr0", "Next");
        var finished = new List<RipJob>();
        queue.DiscFinished += j => { lock (finished) finished.Add(j); };
        var all = WhenAll(queue, bad);

        queue.Enqueue(bad);
        await all;

        Assert.Equal(RipJobState.Failed, bad.State);
        Assert.Contains(bad, finished);
        Assert.False(queue.IsDriveBusy("/dev/sr0"));
        ripper.FailOn = null;
        var nextDone = WhenAll(queue, next);
        queue.Enqueue(next);
        await nextDone;
        Assert.Equal(RipJobState.Done, next.State);
    }

    [Fact]
    public async Task Check_flags_a_second_copy_of_a_disc_already_in_the_queue()
    {
        var ripper = new GatedRipper();
        await using var queue = new RipQueue(ripper, Fast());
        var first = Job("/dev/sr0", "Movie");
        var copy = Job("/dev/sr1", "Movie");
        queue.Enqueue(first);

        Assert.Contains(queue.Check(copy), p => p.StartsWith("Another disc in the queue"));
        ripper.ReleaseAll();
    }

    [Fact]
    public void Preflight_checks_space_in_the_scratch_folder()
    {
        var job = Job("/dev/sr0", "Movie");
        var problems = RipQueue.Preflight(job, p => p == "/scratch" ? 1 : null, "/scratch");
        Assert.Contains(problems, p => p.Contains("scratch folder"));
    }

    /// <summary>Holds every rip until released, to see what runs at the same time.</summary>
    private sealed class GatedRipper : IDiscRipper
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _lock = new();
        private int _running;

        public int MaxConcurrent { get; private set; }

        public void ReleaseAll() => _release.TrySetResult();

        public async Task WaitForRunningAsync(int count)
        {
            for (var i = 0; i < 200; i++)
            {
                lock (_lock) if (_running >= count) break;
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        public Task<string?> GetVersionAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("fake");

        public Task<DiscInfo> ScanAsync(string device, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async Task<string> RipTitleAsync(string device, int titleId, string outputDirectory, IProgress<RipProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            lock (_lock) MaxConcurrent = Math.Max(MaxConcurrent, ++_running);
            try
            {
                await _release.Task.WaitAsync(cancellationToken);
                Directory.CreateDirectory(outputDirectory);
                var file = Path.Combine(outputDirectory, $"title_t{titleId:00}.mkv");
                await File.WriteAllTextAsync(file, "mkv", cancellationToken);
                return file;
            }
            finally
            {
                lock (_lock) _running--;
            }
        }
    }

    private sealed class FakeRipper : IDiscRipper
    {
        public string? LastOutputDirectory { get; private set; }

        public string? FailOn { get; set; }

        public Task<string?> GetVersionAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("fake");

        public Task<DiscInfo> ScanAsync(string device, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string> RipTitleAsync(string device, int titleId, string outputDirectory, IProgress<RipProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            if (device == FailOn) throw new RipFailedException("No disc.");
            LastOutputDirectory = outputDirectory;
            Directory.CreateDirectory(outputDirectory);
            progress?.Report(new RipProgress(0.5, "Saving to MKV file", null));
            var file = Path.Combine(outputDirectory, $"title_t{titleId:00}.mkv");
            File.WriteAllText(file, "mkv");
            return Task.FromResult(file);
        }
    }
}
