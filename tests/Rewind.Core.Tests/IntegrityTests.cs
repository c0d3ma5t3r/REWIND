using Rewind.Core.Discs;
using Rewind.Core.Integrity;
using Rewind.Core.Processes;
using Rewind.Core.Ripping;
using Rewind.Core.Ripping.MakeMkv;
using Rewind.Core.Transcode;

namespace Rewind.Core.Tests;

public class IntegrityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rewind-integrity-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    /// <summary>ffprobe's compact frame lines: video at 25 fps and AC-3 sound every 32 ms, from <paramref name="from"/> to <paramref name="to"/> seconds.</summary>
    private static IEnumerable<string> Frames(double from, double to)
    {
        for (var t = from; t < to; t += 0.04)
            yield return FormattableString.Invariant($"frame|media_type=video|stream_index=0|pts_time={t:0.000}");
        for (var t = from; t < to; t += 0.032)
            yield return FormattableString.Invariant($"frame|media_type=audio|stream_index=1|pts_time={t:0.000}");
    }

    private static VideoCheck Analyse(IEnumerable<string> lines, IEnumerable<string>? errors = null, TimeSpan? length = null, TimeSpan? expected = null)
    {
        var timeline = new FrameTimeline();
        // Real output interleaves the streams; order per stream is what counts.
        foreach (var line in lines) timeline.Feed(line);
        foreach (var e in errors ?? []) timeline.FeedError(e);
        return timeline.Result("/x.mkv", length, expected);
    }

    [Fact]
    public void A_whole_file_is_clean()
    {
        var check = Analyse(Frames(0, 120), length: TimeSpan.FromSeconds(120), expected: TimeSpan.FromSeconds(120.5));
        Assert.True(check.IsClean);
        Assert.Equal("No problems found", check.Summary);
    }

    [Fact]
    public void A_jump_in_the_video_is_a_skip_with_where_and_how_long()
    {
        var check = Analyse(Frames(0, 60).Concat(Frames(64.8, 120)), ["[mpeg2video @ 0x55] ac-tex damaged at 33 26"]);

        var skip = Assert.Single(check.Problems, p => p.Kind == ProblemKind.Skip);
        Assert.Equal(60, skip.At!.Value.TotalSeconds, 0.1);
        Assert.Equal("Skips at 1:00 (5 s missing)", skip.Text);
        // With a skip, even one decoder complaint is worth telling.
        Assert.Contains(check.Problems, p => p.Kind == ProblemKind.Damaged && p.Text == "1 damaged frame");
    }

    [Fact]
    public void A_pause_in_the_sound_alone_is_not_a_skip()
    {
        var lines = Frames(0, 120).Where(l => !(l.Contains("audio") && double.Parse(l[(l.LastIndexOf('=') + 1)..], System.Globalization.CultureInfo.InvariantCulture) is > 30 and < 40));
        Assert.True(Analyse(lines).IsClean);
    }

    [Fact]
    public void A_few_decoder_complaints_without_a_skip_are_ignored_but_many_are_damage()
    {
        Assert.True(Analyse(Frames(0, 10), Enumerable.Repeat("[h264 @ 0x1] non-existing PPS 0 referenced", 3)).IsClean);
        var damaged = Analyse(Frames(0, 10), Enumerable.Repeat("[h264 @ 0x1] error while decoding MB 3 4", 25));
        Assert.Equal("25 damaged frames", Assert.Single(damaged.Problems).Text);
        // Other ffprobe output isn't counted.
        Assert.True(Analyse(Frames(0, 10), Enumerable.Repeat("Input #0, matroska", 30)).IsClean);
    }

    [Fact]
    public void Timestamps_going_back_are_reported()
    {
        var check = Analyse(Frames(0, 30).Concat(Frames(20, 40)));
        Assert.Equal(ProblemKind.Backwards, Assert.Single(check.Problems).Kind);
    }

    [Fact]
    public void A_file_shorter_than_the_disc_title_is_reported()
    {
        var check = Analyse(Frames(0, 100), length: TimeSpan.FromSeconds(100), expected: TimeSpan.FromSeconds(120));
        Assert.Equal("20 s shorter than it should be (1:40 of 2:00)", Assert.Single(check.Problems).Text);
    }

    [Fact]
    public void Many_skips_are_counted_after_the_first_five()
    {
        var lines = Enumerable.Range(0, 8).SelectMany(i => Frames(i * 10, i * 10 + 5));
        var check = Analyse(lines);
        Assert.Equal(6, check.Problems.Count(p => p.Kind == ProblemKind.Skip));
        Assert.Contains(check.Problems, p => p.Text == "2 more skips");
    }

    [Theory]
    [InlineData("Error 'Scsi error - MEDIUM ERROR:L-EC UNCORRECTABLE ERROR' occurred while reading '/VIDEO_TS/VTS_02_1.VOB' at offset '1048576'", 3, 4)]
    [InlineData("Hash check failed for file 00800.m2ts at offset 123, file is corrupt", 0, 1)]
    [InlineData("Encountered 12 errors of type 'Read Error' - see http://www.makemkv.com/errors/read/", 4, 12)]
    [InlineData("Encountered 2 errors of type 'Read Error' - see http://www.makemkv.com/errors/read/", 4, 4)]
    [InlineData("Saving 1 titles into directory file:///tmp", 2, 2)]
    public void Read_errors_are_counted_from_makemkv_messages(string message, int before, int after) =>
        Assert.Equal(after, MakeMkvRipper.CountReadErrors(message, before));

    [Fact]
    public void Makemkv_read_errors_reach_the_progress_reports()
    {
        var dir = Path.Combine(_root, "rip");
        var runner = new FakeProcessRunner(spec =>
        {
            File.WriteAllText(Path.Combine(dir, "title_t00.mkv"), "mkv");
            return (0, [
                "MSG:2003,0,3,\"Error 'Scsi error - MEDIUM ERROR:L-EC UNCORRECTABLE ERROR' occurred while reading '/VIDEO_TS/VTS_02_1.VOB' at offset '1048576'\",\"\"",
                "MSG:2003,0,3,\"Error 'Scsi error - MEDIUM ERROR:L-EC UNCORRECTABLE ERROR' occurred while reading '/VIDEO_TS/VTS_02_1.VOB' at offset '1050624'\",\"\"",
                "MSG:5004,0,2,\"1 titles saved\",\"\"",
            ]);
        });
        Directory.CreateDirectory(dir);
        var reports = new List<RipProgress>();
        var file = new MakeMkvRipper(runner).RipTitleAsync("/dev/sr0", 0, dir, new SyncProgress(reports.Add), TestContext.Current.CancellationToken).Result;

        Assert.EndsWith("title_t00.mkv", file);
        Assert.Equal(2, reports[^1].ReadErrors);
    }

    [Fact]
    public void A_repair_encodes_at_a_constant_frame_rate()
    {
        var normal = HandBrakeEncoder.Arguments("in.mkv", "out.mkv", DiscType.Dvd, new EncodeSettings());
        var repair = HandBrakeEncoder.Arguments("in.mkv", "out.mkv", DiscType.Dvd, new EncodeSettings(), closeGaps: true);
        Assert.Contains("--vfr", normal);
        Assert.DoesNotContain("--vfr", repair);
        Assert.Contains("--cfr", repair);
        Assert.Contains("--decomb", repair);
    }

    [Fact]
    public void The_original_is_kept_in_a_hidden_folder_media_servers_skip()
    {
        var file = Path.Combine(_root, "Doctor Who (2005)", "Season 01", "Rose S01E01.mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "first");

        var kept = VideoRepairer.KeepOriginal(file, _root);
        File.WriteAllText(file, "second");
        var keptAgain = VideoRepairer.KeepOriginal(file, _root);

        var originals = Path.Combine(_root, VideoRepairer.OriginalsFolderName);
        Assert.Equal(Path.Combine(originals, "Doctor Who (2005)", "Season 01", "Rose S01E01.mkv"), kept);
        Assert.Equal(Path.Combine(originals, "Doctor Who (2005)", "Season 01", "Rose S01E01 (2).mkv"), keptAgain);
        Assert.Equal("first", File.ReadAllText(kept));
        Assert.False(File.Exists(file));
        Assert.True(File.Exists(Path.Combine(originals, ".ignore")));
        Assert.Equal("*\n", File.ReadAllText(Path.Combine(originals, ".plexignore")));
    }

    [Fact]
    public void The_store_forgets_a_check_once_the_file_changes()
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "a.mkv");
        File.WriteAllText(file, "abc");
        var store = new VideoCheckStore(Path.Combine(_root, "checks.json"));
        store.Save(new VideoCheck(file, TimeSpan.FromMinutes(45), [new VideoProblem(ProblemKind.Skip, "Skips at 1:00 (5 s missing)")], DateTimeOffset.UtcNow));

        var again = new VideoCheckStore(Path.Combine(_root, "checks.json"));
        Assert.Equal("Skips at 1:00 (5 s missing)", again.Find(file)!.Summary);
        Assert.Single(again.Damaged());

        File.WriteAllText(file, "abcdef");
        Assert.Null(again.Find(file));
        Assert.Empty(again.Damaged());
    }

    [Fact]
    public async Task A_rip_marks_damaged_files_and_still_saves_them()
    {
        var store = new VideoCheckStore(Path.Combine(_root, "checks.json"));
        var checker = new FakeChecker();
        await using var queue = new RipQueue(new ReadErrorRipper(3), new RipQueueOptions
        {
            StartGap = TimeSpan.Zero, FreeSpace = _ => null, Encoder = new CopyEncoder(), Checker = checker, CheckStore = store,
        });
        var shows = Path.Combine(_root, "Shows");
        var target = Path.Combine(shows, "Doctor Who (2005)", "Season 01", "Rose S01E01.mkv");
        var output = new OutputPlan(RipOutput.Both, shows, Path.Combine(_root, "Shows (lossless)"), DiscType.Dvd);
        var title = new TitleInfo(0, null, TimeSpan.FromMinutes(45), 100, 0, null, null, []);
        var job = new RipJob("/dev/sr0", "DR_WHO_D1", shows, [new PlannedTitle(title, target) { Output = output }]);
        var done = new TaskCompletionSource();
        queue.JobChanged += j => { if (j.State is RipJobState.Done or RipJobState.Failed) done.TrySetResult(); };

        queue.Enqueue(job);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(RipJobState.Done, job.State);
        Assert.True(File.Exists(target));
        // The disc title's length is what the read file is held to; the smaller copy is held to the read file's.
        Assert.Equal([TimeSpan.FromMinutes(45), TimeSpan.FromMinutes(44)], checker.Expected);
        Assert.Equal(2, job.Damaged.Count);
        var lossless = Path.Combine(_root, "Shows (lossless)", "Doctor Who (2005)", "Season 01", "Rose S01E01.mkv");
        var check = store.Find(lossless)!;
        Assert.Equal("Skips at 12:31 (5 s missing) · 3 spots on the disc could not be read", check.Summary);
        Assert.True(check.FromDisc);
        // The smaller copy carries the damage of what it was made from, and says it came from the disc.
        Assert.True(store.Find(target)!.FromDisc);
        Assert.EndsWith("· 2 files skip or are damaged", job.Step);
        Assert.Contains("Clean it and rip it again", RipQueue.DamageNote(job));
        Assert.Equal(DiscProgressState.Saved, SessionProgress.StateOf(job).State);
        Assert.NotNull(SessionProgress.StateOf(job).Detail);
    }

    [Fact]
    public async Task With_checks_off_nothing_is_checked()
    {
        var checker = new FakeChecker();
        await using var queue = new RipQueue(new ReadErrorRipper(0), new RipQueueOptions
        {
            StartGap = TimeSpan.Zero, FreeSpace = _ => null, Checker = checker, CheckFiles = () => false,
        });
        var target = Path.Combine(_root, "Movie (2010)", "Movie (2010).mkv");
        var job = new RipJob("/dev/sr0", "DISC", _root, [new PlannedTitle(new TitleInfo(0, null, TimeSpan.FromMinutes(90), 100, 0, null, null, []), target)]);
        var done = new TaskCompletionSource();
        queue.JobChanged += j => { if (j.State is RipJobState.Done or RipJobState.Failed) done.TrySetResult(); };

        queue.Enqueue(job);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(RipJobState.Done, job.State);
        Assert.Empty(checker.Expected);
        Assert.Empty(job.Damaged);
    }

    [Fact]
    public async Task Real_ffprobe_finds_the_skip_where_part_of_a_file_is_missing()
    {
        var runner = new ProcessRunner();
        Assert.SkipWhen(runner.Resolve("ffmpeg") is null || runner.Resolve("ffprobe") is null, "ffmpeg is not installed.");
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var good = Path.Combine(_root, "good.mkv");
        var made = await runner.RunAsync(new ProcessSpec("ffmpeg", "-v", "error", "-y",
            "-f", "lavfi", "-i", "testsrc2=size=720x576:rate=25", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
            "-t", "30", "-c:v", "mpeg2video", "-b:v", "5M", "-g", "15", "-c:a", "ac3", good), cancellationToken: ct);
        Assert.True(made.Succeeded, string.Join('\n', made.StdErr));

        // What a scratched disc leaves: a run of sectors missing from the middle of the file.
        var bytes = await File.ReadAllBytesAsync(good, ct);
        var cut = Path.Combine(_root, "cut.mkv");
        await File.WriteAllBytesAsync(cut, [.. bytes.AsSpan(0, bytes.Length / 2), .. bytes.AsSpan(bytes.Length / 2 + 2048 * 600)], ct);

        var checker = new VideoChecker(runner);
        var clean = await checker.CheckAsync(good, TimeSpan.FromSeconds(30), cancellationToken: ct);
        Assert.True(clean.IsClean, clean.Summary);
        Assert.Equal(30, clean.Duration.TotalSeconds, 0.5);

        var reports = new List<double>();
        var damaged = await checker.CheckAsync(cut, TimeSpan.FromSeconds(30), new SyncDouble(reports.Add), ct);
        var skip = Assert.Single(damaged.Problems, p => p.Kind == ProblemKind.Skip);
        Assert.InRange(skip.At!.Value.TotalSeconds, 13, 17);
        Assert.InRange(skip.Missing!.Value.TotalSeconds, 1, 6);
        Assert.Equal(1, reports[^1]);
    }

    private sealed class SyncProgress(Action<RipProgress> report) : IProgress<RipProgress>
    {
        public void Report(RipProgress value) => report(value);
    }

    private sealed class SyncDouble(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    /// <summary>Finds a skip in every read file ("mkv"), and in nothing else, and notes the length each was held to.</summary>
    private sealed class FakeChecker : IVideoChecker
    {
        public List<TimeSpan?> Expected { get; } = new();

        public async Task<VideoCheck> CheckAsync(string path, TimeSpan? expected = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            lock (Expected) Expected.Add(expected);
            var text = await File.ReadAllTextAsync(path, cancellationToken);
            return new VideoCheck(path, TimeSpan.FromMinutes(44),
                text == "mkv" ? [new VideoProblem(ProblemKind.Skip, "Skips at 12:31 (5 s missing)", TimeSpan.FromSeconds(751), TimeSpan.FromSeconds(5))] : [],
                DateTimeOffset.UtcNow);
        }
    }

    private sealed class CopyEncoder : IVideoEncoder
    {
        public async Task EncodeAsync(string input, string output, DiscType source, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
            await File.WriteAllTextAsync(output, "smaller of " + await File.ReadAllTextAsync(input, cancellationToken), cancellationToken);
    }

    private sealed class ReadErrorRipper(int readErrors) : IDiscRipper
    {
        public Task<string?> GetVersionAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("fake");

        public Task<DiscInfo> ScanAsync(string device, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string> RipTitleAsync(string device, int titleId, string outputDirectory, IProgress<RipProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(outputDirectory);
            progress?.Report(new RipProgress(1, "Saving to MKV file", null, readErrors));
            var file = Path.Combine(outputDirectory, $"title_t{titleId:00}.mkv");
            File.WriteAllText(file, "mkv");
            return Task.FromResult(file);
        }
    }
}
