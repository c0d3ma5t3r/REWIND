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
        await using var queue = new RipQueue(ripper);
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

    private sealed class FakeRipper : IDiscRipper
    {
        public string? LastOutputDirectory { get; private set; }

        public Task<string?> GetVersionAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("fake");

        public Task<DiscInfo> ScanAsync(string device, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string> RipTitleAsync(string device, int titleId, string outputDirectory, IProgress<RipProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            LastOutputDirectory = outputDirectory;
            Directory.CreateDirectory(outputDirectory);
            progress?.Report(new RipProgress(0.5, "Saving to MKV file", null));
            var file = Path.Combine(outputDirectory, $"title_t{titleId:00}.mkv");
            File.WriteAllText(file, "mkv");
            return Task.FromResult(file);
        }
    }
}
