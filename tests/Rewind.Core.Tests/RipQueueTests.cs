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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_title_holding_several_episodes_is_split_and_each_saved(bool useScratch)
    {
        var ripper = new FakeRipper();
        var scratch = useScratch ? Path.Combine(_root, "scratch") : null;
        var options = Fast(scratch: scratch);
        await using var queue = new RipQueue(ripper, new RipQueueOptions
        {
            MaxParallelRips = options.MaxParallelRips, ScratchFolder = options.ScratchFolder, StartGap = TimeSpan.Zero,
            FreeSpace = _ => null, Splitter = new FakeSplitter(),
        });
        var targets = Enumerable.Range(1, 3).Select(n => Path.Combine(_root, "Show", "Season 01", $"Show S01E0{n}.mkv")).ToList();
        var job = new RipJob("/dev/sr0", "DISC", _root, [new PlannedTitle(T(0), targets[0]) { SplitTargets = targets }]);
        var done = new TaskCompletionSource();
        queue.JobChanged += j => { if (j.State is RipJobState.Done or RipJobState.Failed) done.TrySetResult(); };

        queue.Enqueue(job);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(RipJobState.Done, job.State);
        Assert.Equal(["part 1", "part 2", "part 3"], targets.Select(File.ReadAllText));
        Assert.Equal("Saved 3 episodes · lossless", job.Step);
        Assert.False(Directory.Exists(Path.Combine(_root, RipQueue.PartialFolderName)));
    }

    [Fact]
    public async Task The_drive_reads_the_next_title_while_the_last_one_is_split()
    {
        var ripper = new FakeRipper();
        var splitter = new FakeSplitter { WaitFor = ripper.Ripping(1) };
        await using var queue = new RipQueue(ripper, new RipQueueOptions
        {
            StartGap = TimeSpan.Zero, FreeSpace = _ => null, Splitter = splitter,
        });
        var season = Path.Combine(_root, "Show", "Season 01");
        var first = Enumerable.Range(1, 2).Select(n => Path.Combine(season, $"e{n}.mkv")).ToList();
        var job = new RipJob("/dev/sr0", "DISC", _root,
            [new PlannedTitle(T(0), first[0]) { SplitTargets = first }, new PlannedTitle(T(1), Path.Combine(season, "e3.mkv"))]);
        var done = new TaskCompletionSource();
        queue.JobChanged += j => { if (j.State is RipJobState.Done or RipJobState.Failed) done.TrySetResult(); };

        queue.Enqueue(job);
        // The split of title 0 finishes only once title 1 is being read; a split that held up the drive never would.
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(RipJobState.Done, job.State);
        Assert.All(first.Append(Path.Combine(season, "e3.mkv")), f => Assert.True(File.Exists(f)));
    }

    [Fact]
    public void Preflight_checks_every_split_target()
    {
        Directory.CreateDirectory(_root);
        var second = Path.Combine(_root, "e2.mkv");
        File.WriteAllText(second, "x");
        var job = new RipJob("/dev/sr0", "DISC", _root,
            [new PlannedTitle(T(0), Path.Combine(_root, "e1.mkv")) { SplitTargets = [Path.Combine(_root, "e1.mkv"), second] }]);

        Assert.Contains(RipQueue.Preflight(job, _ => null), p => p == $"{second} already exists.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ripping_both_saves_the_smaller_copy_and_the_lossless_one_in_its_own_folder(bool useScratch)
    {
        var ripper = new FakeRipper();
        var encoder = new FakeEncoder();
        var scratch = useScratch ? Path.Combine(_root, "scratch") : null;
        await using var queue = new RipQueue(ripper, new RipQueueOptions
        {
            ScratchFolder = () => scratch, StartGap = TimeSpan.Zero, FreeSpace = _ => null, Encoder = encoder,
        });
        var movies = Path.Combine(_root, "Movies");
        var lossless = Path.Combine(_root, "Movies (lossless)");
        var target = Path.Combine(movies, "Movie (2010)", "Movie (2010).mkv");
        var output = new OutputPlan(Transcode.RipOutput.Both, movies, lossless, DiscType.Dvd);
        var job = new RipJob("/dev/sr0", "DISC", movies, [new PlannedTitle(T(0), target) { Output = output }]);
        var done = new TaskCompletionSource();
        queue.JobChanged += j => { if (j.State is RipJobState.Done or RipJobState.Failed) done.TrySetResult(); };

        queue.Enqueue(job);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(RipJobState.Done, job.State);
        Assert.Equal("Saved 1 title(s) · smaller copies (HEVC) and lossless", job.Step);
        Assert.Equal("smaller of mkv", File.ReadAllText(target));
        Assert.Equal("mkv", File.ReadAllText(Path.Combine(lossless, "Movie (2010)", "Movie (2010).mkv")));
        Assert.Equal(DiscType.Dvd, encoder.LastSource);
        Assert.Equal(2, job.SavedFiles.Count);
        Assert.Null(job.BackgroundStep);
        Assert.False(Directory.Exists(Path.Combine(movies, RipQueue.PartialFolderName)));
    }

    [Fact]
    public async Task Smaller_copies_count_one_to_the_total_as_episodes_are_saved()
    {
        RipJob? job = null;
        // As with real encodes, which take far longer than saving: each episode is saved before the next encode starts.
        var encoder = new FakeEncoder
        {
            BeforeEach = async before => { while (job!.Placed.Count < before) await Task.Delay(10); },
        };
        await using var queue = new RipQueue(new FakeRipper(), new RipQueueOptions
        {
            StartGap = TimeSpan.Zero, FreeSpace = _ => null, Encoder = encoder,
        });
        var output = new OutputPlan(Transcode.RipOutput.Smaller, _root);
        job = new RipJob("/dev/sr0", "DISC", _root, Enumerable.Range(0, 4)
            .Select(i => new PlannedTitle(T(i), Path.Combine(_root, "Show", "Season 01", $"Show S01E0{i + 1}.mkv")) { Output = output }).ToList());
        var numbers = new List<string>();
        var done = new TaskCompletionSource();
        queue.JobChanged += j =>
        {
            if (j.Encode is { } e) lock (numbers) { var n = $"{e.Number} of {e.Total}"; if (!numbers.Contains(n)) numbers.Add(n); }
            if (j.State is RipJobState.Done or RipJobState.Failed) done.TrySetResult();
        };

        queue.Enqueue(job);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(RipJobState.Done, job.State);
        Assert.Equal(["1 of 4", "2 of 4", "3 of 4", "4 of 4"], numbers);
    }

    [Fact]
    public async Task A_smaller_copy_alone_leaves_no_lossless_file_and_episodes_keep_their_nfo()
    {
        var ripper = new FakeRipper();
        await using var queue = new RipQueue(ripper, new RipQueueOptions
        {
            StartGap = TimeSpan.Zero, FreeSpace = _ => null, Encoder = new FakeEncoder(),
        });
        var target = Path.Combine(_root, "Show", "Season 00", "Special S00E01.mkv");
        var output = new OutputPlan(Transcode.RipOutput.Smaller, _root);
        var job = new RipJob("/dev/sr0", "DISC", _root, [new PlannedTitle(T(0), target)
        {
            Output = output,
            Sidecars = new Dictionary<string, Sidecar> { [target] = new(Path.ChangeExtension(target, ".nfo"), "<episodedetails/>") },
        }]);
        var done = new TaskCompletionSource();
        queue.JobChanged += j => { if (j.State is RipJobState.Done or RipJobState.Failed) done.TrySetResult(); };

        queue.Enqueue(job);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(RipJobState.Done, job.State);
        Assert.Equal("Saved 1 title(s) · smaller copies (HEVC)", job.Step);
        Assert.Equal("smaller of mkv", File.ReadAllText(target));
        Assert.Equal("<episodedetails/>", File.ReadAllText(Path.ChangeExtension(target, ".nfo")));
        Assert.Equal([target, Path.ChangeExtension(target, ".nfo")], Directory.GetFiles(Path.GetDirectoryName(target)!).Order());
        Assert.False(Directory.Exists(Path.Combine(_root, RipQueue.PartialFolderName)));
    }

    [Fact]
    public void Preflight_checks_space_in_the_lossless_folder()
    {
        var lossless = Path.Combine(_root, "Movies (lossless)");
        var job = new RipJob("/dev/sr0", "DISC", _root, [new PlannedTitle(T(0, 1_000_000), Path.Combine(_root, "m.mkv"))
        {
            Output = new OutputPlan(Transcode.RipOutput.Both, _root, lossless),
        }]);

        var problems = RipQueue.Preflight(job, p => p == lossless ? 10 : null);

        Assert.Contains(problems, p => p.StartsWith($"Not enough space in {lossless}", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_held_disc_is_read_then_waits_and_is_saved_under_the_approved_names(bool useScratch)
    {
        var ripper = new FakeRipper();
        await using var queue = new RipQueue(ripper, Fast(scratch: useScratch ? Path.Combine(_root, "scratch") : null));
        var job = new RipJob("/dev/sr0", "DISC", _root, [new PlannedTitle(T(0), ""), new PlannedTitle(T(1), "")])
        {
            HoldForReview = true, ReviewData = "{\"note\":1}",
        };
        var held = new TaskCompletionSource();
        var released = new TaskCompletionSource();
        queue.JobChanged += j => { if (j.State == RipJobState.AwaitingReview) held.TrySetResult(); };
        queue.DiscFinished += _ => released.TrySetResult();

        queue.Enqueue(job);
        await held.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.True(released.Task.IsCompleted);
        Assert.Equal(2, job.HeldFiles.Count);
        Assert.Empty(Directory.GetFiles(_root, "*.mkv"));

        // Listed again by another queue, as after a restart.
        await using (var other = new RipQueue(new FakeRipper(), Fast(scratch: useScratch ? Path.Combine(_root, "scratch") : null)))
        {
            var restored = Assert.Single(other.RestoreHeld([_root]));
            Assert.Equal(job.Id, restored.Id);
            Assert.Equal("{\"note\":1}", restored.ReviewData);
            Assert.Equal(RipJobState.AwaitingReview, restored.State);
        }

        var target = Path.Combine(_root, "Show", "Season 01", "Show S01E01.mkv");
        var done = new TaskCompletionSource();
        queue.JobChanged += j => { if (j.State is RipJobState.Done or RipJobState.Failed) done.TrySetResult(); };
        Assert.Empty(queue.Approve(job, _root, [new PlannedTitle(T(1), target)]));
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(RipJobState.Done, job.State);
        Assert.True(File.Exists(target));
        Assert.False(Directory.Exists(job.HeldFolder));
    }

    [Fact]
    public async Task Approving_a_name_that_exists_saves_nothing_and_discard_deletes_the_files()
    {
        var ripper = new FakeRipper();
        await using var queue = new RipQueue(ripper, Fast());
        var job = new RipJob("/dev/sr0", "DISC", _root, [new PlannedTitle(T(0), "")]) { HoldForReview = true };
        var held = new TaskCompletionSource();
        queue.JobChanged += j => { if (j.State == RipJobState.AwaitingReview) held.TrySetResult(); };
        queue.Enqueue(job);
        await held.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        var existing = Path.Combine(_root, "taken.mkv");
        File.WriteAllText(existing, "x");
        Assert.Contains(queue.Approve(job, _root, [new PlannedTitle(T(0), existing)]), p => p.Contains("already exists"));
        Assert.Equal(RipJobState.AwaitingReview, job.State);

        queue.Discard(job);
        Assert.Equal(RipJobState.Cancelled, job.State);
        Assert.False(Directory.Exists(job.HeldFolder));
    }

    [Fact]
    public async Task Closing_during_the_encodes_carries_on_from_the_first_unsaved_episode_next_time()
    {
        var targets = Enumerable.Range(1, 3).Select(n => Path.Combine(_root, "Show", "Season 01", $"Show S01E0{n}.mkv")).ToList();
        var stuck = new StuckEncoder(encodeBeforeStuck: 1);
        var job = new RipJob("/dev/sr0", "DISC", _root, [new PlannedTitle(T(0), targets[0])
        {
            SplitTargets = targets, Output = new OutputPlan(Transcode.RipOutput.Smaller, _root),
        }]);
        await using (var first = new RipQueue(new FakeRipper(), new RipQueueOptions
        {
            StartGap = TimeSpan.Zero, FreeSpace = _ => null, Splitter = new FakeSplitter(), Encoder = stuck,
        }))
        {
            first.Enqueue(job);
            await stuck.Stuck.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        } // REWIND closes in the middle of episode 2's encode.

        Assert.Equal("smaller of part 1", File.ReadAllText(targets[0]));
        Assert.False(File.Exists(targets[1]));

        var encoder = new FakeEncoder();
        await using var second = new RipQueue(new FakeRipper(), new RipQueueOptions
        {
            StartGap = TimeSpan.Zero, FreeSpace = _ => null, Splitter = new FakeSplitter(), Encoder = encoder,
        });
        var done = new TaskCompletionSource();
        second.JobChanged += j => { if (j.State is RipJobState.Done or RipJobState.Failed) done.TrySetResult(); };
        var resumed = Assert.Single(second.ResumeInterrupted([_root]));
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(RipJobState.Done, resumed.State);
        Assert.Equal(["smaller of part 1", "smaller of part 2", "smaller of part 3"], targets.Select(File.ReadAllText));
        Assert.Equal(2, encoder.Count);
        Assert.Equal(3, resumed.SavedFiles.Count);
        Assert.False(Directory.Exists(Path.Combine(_root, RipQueue.PartialFolderName)));
    }

    private RipQueue Encoding(Transcode.IVideoEncoder encoder, string? scratch = null) => new(new FakeRipper(), new RipQueueOptions
    {
        StartGap = TimeSpan.Zero, FreeSpace = _ => null, ScratchFolder = () => scratch, Splitter = new FakeSplitter(), Encoder = encoder,
    });

    private string Episode(int n) => Path.Combine(_root, "Show", "Season 01", $"Show S01E0{n}.mkv");

    /// <summary>One title per episode, as on most discs.</summary>
    private List<PlannedTitle> Episodes(int count, Transcode.RipOutput output = Transcode.RipOutput.Smaller) => Enumerable.Range(1, count)
        .Select(n => new PlannedTitle(T(n), Episode(n)) { Output = new OutputPlan(output, _root, _root + "/lossless") }).ToList();

    private static async Task Until(RipQueue queue, Func<bool> done)
    {
        var reached = new TaskCompletionSource();
        queue.JobChanged += _ => { if (done()) reached.TrySetResult(); };
        if (done()) reached.TrySetResult();
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    /// <summary>Reads a disc held for review, approves its names and waits until the encoder is stuck.</summary>
    private async Task<RipJob> ApproveUntilStuck(RipQueue queue, StuckEncoder stuck, List<PlannedTitle> titles)
    {
        var job = new RipJob("/dev/sr0", "DISC", _root, titles.Select(t => new PlannedTitle(t.Title, "")).ToList()) { HoldForReview = true, ReviewData = "notes" };
        queue.Enqueue(job);
        await Until(queue, () => job.State == RipJobState.AwaitingReview);
        Assert.Empty(queue.Approve(job, _root, titles));
        await stuck.Stuck.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        return job;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Closing_while_an_approved_disc_encodes_carries_on_next_time_without_asking_again(bool useScratch)
    {
        var scratch = useScratch ? Path.Combine(_root, "scratch") : null;
        // FinishTitle runs per title, so which one is saved first isn't fixed: one is, two are not.
        var stuck = new StuckEncoder(encodeBeforeStuck: 1);
        await using (var first = Encoding(stuck, scratch))
        {
            await ApproveUntilStuck(first, stuck, Episodes(3));
            await Until(first, () => first.Jobs[0].Placed.Count == 1);
        }

        var encoder = new FakeEncoder();
        await using var second = Encoding(encoder, scratch);
        Assert.Empty(second.RestoreHeld([_root]));
        var resumed = Assert.Single(second.ResumeInterrupted([_root]));
        await Until(second, () => !resumed.IsActive);

        Assert.Equal(RipJobState.Done, resumed.State);
        Assert.Equal(2, encoder.Count);
        Assert.All(Enumerable.Range(1, 3), n => Assert.True(File.Exists(Episode(n))));
        Assert.Equal(3, resumed.SavedFiles.Count);
        Assert.False(Directory.Exists(Path.Combine(_root, RipQueue.PartialFolderName)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stopping_an_encode_keeps_the_files_and_resume_carries_on(bool restart)
    {
        var stuck = new StuckEncoder(encodeBeforeStuck: 1, stuckOnce: true);
        var queue = Encoding(stuck);
        try
        {
            var job = new RipJob("/dev/sr0", "DISC", _root, Episodes(3));
            queue.Enqueue(job);
            await stuck.Stuck.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await Until(queue, () => job.State == RipJobState.Writing);
            queue.Cancel(job);
            await Until(queue, () => job.CanResume);
            queue.ClearFinished();
            Assert.Single(queue.Jobs);

            if (restart)
            {
                await queue.DisposeAsync();
                queue = Encoding(stuck);
                Assert.Empty(queue.ResumeInterrupted([_root])); // Stopped by hand: it waits for Resume.
                job = Assert.Single(queue.Jobs);
                Assert.True(job.CanResume);
            }

            Assert.Empty(queue.Resume(job));
            await Until(queue, () => !job.IsActive);
            Assert.Equal(RipJobState.Done, job.State);
            Assert.All(Enumerable.Range(1, 3), n => Assert.True(File.Exists(Episode(n))));
            Assert.Equal(3, job.SavedFiles.Count);
            Assert.False(Directory.Exists(Path.Combine(_root, RipQueue.PartialFolderName)));
        }
        finally { await queue.DisposeAsync(); }
    }

    [Fact]
    public async Task A_failed_encode_keeps_the_read_files_and_delete_files_removes_them()
    {
        await using var queue = Encoding(new FakeEncoder { BeforeEach = n => n == 1 ? throw new RipFailedException("HandBrakeCLI was killed") : Task.CompletedTask });
        var job = new RipJob("/dev/sr0", "DISC", _root, Episodes(2));
        queue.Enqueue(job);
        await Until(queue, () => job.State == RipJobState.Failed);
        Assert.True(job.CanResume);
        Assert.Contains(job.HeldFiles.Values, File.Exists);

        queue.Discard(job);

        Assert.False(job.CanResume);
        Assert.Equal(RipJobState.Cancelled, job.State);
        Assert.False(Directory.Exists(Path.Combine(_root, RipQueue.PartialFolderName)));
    }

    [Fact]
    public async Task A_disc_an_older_version_left_half_saved_is_listed_again_and_saves_the_rest()
    {
        var stuck = new StuckEncoder(encodeBeforeStuck: 1);
        string dir;
        await using (var first = Encoding(stuck))
        {
            var job = await ApproveUntilStuck(first, stuck, Episodes(3));
            await Until(first, () => job.Placed.Count == 1);
            dir = job.HeldFolder!;
            // Up to 0.20.0 only review.json was kept, with the files saved so far.
            HeldJobStore.Save(job);
        }
        File.Delete(Path.Combine(dir, ResumeStore.FileName));

        await using var second = Encoding(new FakeEncoder());
        var held = Assert.Single(second.RestoreHeld([_root]));
        Assert.Equal("notes", held.ReviewData);
        Assert.Empty(second.Approve(held, _root, Episodes(3)));
        await Until(second, () => held.State is RipJobState.Done or RipJobState.AwaitingReview);

        Assert.Equal(RipJobState.Done, held.State);
        Assert.Equal(3, held.SavedFiles.Count);
    }

    [Fact]
    public async Task An_approved_disc_that_fails_after_a_restart_goes_back_to_the_review_list()
    {
        var stuck = new StuckEncoder(encodeBeforeStuck: 0);
        await using (var first = Encoding(stuck)) await ApproveUntilStuck(first, stuck, Episodes(1));

        await using (var second = Encoding(new FakeEncoder { BeforeEach = _ => throw new RipFailedException("no") }))
        {
            var job = Assert.Single(second.ResumeInterrupted([_root]));
            await Until(second, () => job.State == RipJobState.AwaitingReview);
            Assert.Equal("notes", job.ReviewData);
        }

        await using var third = Encoding(new FakeEncoder());
        Assert.Empty(third.ResumeInterrupted([_root]));
        Assert.Single(third.RestoreHeld([_root]));
    }

    [Fact]
    public async Task Clear_finished_takes_off_saved_discs_but_keeps_ones_waiting_for_review()
    {
        await using var queue = new RipQueue(new FakeRipper(), Fast());
        var saved = Job("/dev/sr0", "SAVED");
        var held = new RipJob("/dev/sr1", "HELD", _root, [new PlannedTitle(T(0), "")]) { HoldForReview = true };
        var all = WhenAll(queue, saved, held);
        queue.Enqueue(saved);
        queue.Enqueue(held);
        await all;
        IReadOnlyList<RipJob>? cleared = null;
        queue.JobsCleared += c => cleared = c;

        queue.ClearFinished();

        Assert.Equal([saved], cleared);
        Assert.Equal([held], queue.Jobs);
    }

    /// <summary>Encodes the first few files, then hangs until cancelled (REWIND being closed).</summary>
    private sealed class StuckEncoder(int encodeBeforeStuck, bool stuckOnce = false) : Transcode.IVideoEncoder
    {
        private int _count;
        public TaskCompletionSource Stuck { get; } = new();

        public async Task EncodeAsync(string input, string output, DiscType source, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _count) > encodeBeforeStuck && !(stuckOnce && Stuck.Task.IsCompleted))
            {
                Stuck.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            await File.WriteAllTextAsync(output, "smaller of " + await File.ReadAllTextAsync(input, cancellationToken), cancellationToken);
        }
    }

    private sealed class FakeEncoder : Transcode.IVideoEncoder
    {
        public int Count;
        public DiscType? LastSource { get; private set; }

        /// <summary>Runs before each encode, given how many started before it.</summary>
        public Func<int, Task>? BeforeEach { get; init; }

        public async Task EncodeAsync(string input, string output, DiscType source, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            LastSource = source;
            var before = Interlocked.Increment(ref Count) - 1;
            if (BeforeEach is not null) await BeforeEach(before);
            progress?.Report(0.5);
            await File.WriteAllTextAsync(output, "smaller of " + await File.ReadAllTextAsync(input, cancellationToken), cancellationToken);
        }
    }

    private sealed class FakeSplitter : IEpisodeSplitter
    {
        public Task WaitFor { get; init; } = Task.CompletedTask;

        public async Task<IReadOnlyList<string>> SplitAsync(string file, int parts, string outputDir, CancellationToken cancellationToken = default)
        {
            await WaitFor.WaitAsync(cancellationToken);
            Directory.CreateDirectory(outputDir);
            var files = new List<string>();
            for (var i = 1; i <= parts; i++)
            {
                var f = Path.Combine(outputDir, $"episode-{i:000}.mkv");
                await File.WriteAllTextAsync(f, $"part {i}", cancellationToken);
                files.Add(f);
            }
            return files;
        }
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
    public async Task A_disc_read_again_keeps_the_episodes_its_failed_rip_saved()
    {
        await using var queue = new RipQueue(new FakeRipper(), Fast());
        var titles = Enumerable.Range(1, 2).Select(n => new PlannedTitle(T(n), Episode(n))).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(Episode(1))!);
        File.WriteAllText(Episode(1), "saved by the failed rip");
        var again = new RipJob("/dev/sr0", "DISC", _root, titles);
        Assert.NotEmpty(queue.Check(again));

        again.KeepSaved([Episode(1), "/somewhere/else.mkv"]);
        Assert.Empty(queue.Check(again));
        var done = WhenAll(queue, again);
        queue.Enqueue(again);
        await done;

        Assert.Equal(RipJobState.Done, again.State);
        Assert.Equal("saved by the failed rip", File.ReadAllText(Episode(1)));
        Assert.True(File.Exists(Episode(2)));
        Assert.Equal([Episode(1), Episode(2)], again.SavedFiles);
    }

    [Fact]
    public async Task A_failed_rip_frees_the_drive_and_reports_the_disc_finished()
    {
        var ripper = new FakeRipper { FailOn = "/dev/sr0" };
        await using var queue = new RipQueue(ripper, Fast());
        var bad = Job("/dev/sr0", "Bad");
        var next = Job("/dev/sr0", "Next");
        // The job turns Failed a moment before the drive is freed and DiscFinished is raised, so wait for that.
        var finished = new TaskCompletionSource<RipJob>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.DiscFinished += j => finished.TrySetResult(j);

        queue.Enqueue(bad);
        var reported = await finished.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(RipJobState.Failed, bad.State);
        Assert.Same(bad, reported);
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
        private readonly Dictionary<int, TaskCompletionSource> _started = new();

        public string? LastOutputDirectory { get; private set; }

        /// <summary>Completes when the given title starts ripping.</summary>
        public Task Ripping(int titleId) => Started(titleId).Task;

        private TaskCompletionSource Started(int titleId)
        {
            lock (_started)
            {
                if (!_started.TryGetValue(titleId, out var tcs)) _started[titleId] = tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                return tcs;
            }
        }

        public string? FailOn { get; set; }

        public Task<string?> GetVersionAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("fake");

        public Task<DiscInfo> ScanAsync(string device, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string> RipTitleAsync(string device, int titleId, string outputDirectory, IProgress<RipProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            if (device == FailOn) throw new RipFailedException("No disc.");
            Started(titleId).TrySetResult();
            LastOutputDirectory = outputDirectory;
            Directory.CreateDirectory(outputDirectory);
            progress?.Report(new RipProgress(0.5, "Saving to MKV file", null));
            var file = Path.Combine(outputDirectory, $"title_t{titleId:00}.mkv");
            File.WriteAllText(file, "mkv");
            return Task.FromResult(file);
        }
    }
}
