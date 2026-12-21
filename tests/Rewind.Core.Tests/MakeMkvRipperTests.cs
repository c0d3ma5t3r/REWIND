using Rewind.Core.Ripping;
using Rewind.Core.Ripping.MakeMkv;

namespace Rewind.Core.Tests;

public class MakeMkvRipperTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rewind-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public async Task Scan_uses_the_device_and_the_same_minlength_as_rips()
    {
        var runner = new FakeProcessRunner(_ => (0, FakeProcessRunner.Fixture("makemkv-info-bluray.txt")));
        var ripper = new MakeMkvRipper(runner, minLengthSeconds: () => 90);

        var disc = await ripper.ScanAsync("/dev/sr0", TestContext.Current.CancellationToken);

        Assert.Equal(3, disc.Titles.Count);
        Assert.Equal(["-r", "--minlength=90", "--noscan", "info", "dev:/dev/sr0"], runner.Calls.Single().Arguments);
    }

    [Fact]
    public async Task Rip_reports_progress_and_returns_the_new_file()
    {
        var runner = new FakeProcessRunner(spec =>
        {
            var outDir = spec.Arguments[^1];
            File.WriteAllText(Path.Combine(outDir, "Sample_Feature_t00.mkv"), "x");
            return (0, FakeProcessRunner.Fixture("makemkv-rip-progress.txt"));
        });
        var ripper = new MakeMkvRipper(runner, minLengthSeconds: () => 120);
        var reports = new List<RipProgress>();

        var file = await ripper.RipTitleAsync("/dev/sr0", 0, _dir, new SyncProgress(reports.Add), TestContext.Current.CancellationToken);

        Assert.EndsWith("Sample_Feature_t00.mkv", file);
        Assert.Equal(["-r", "--minlength=120", "--noscan", "--progress=-same", "mkv", "dev:/dev/sr0", "0", _dir], runner.Calls.Single().Arguments);
        Assert.Contains(reports, r => r.Fraction is > 0.7 and < 0.8 && r.Step == "Saving to MKV file");
        Assert.Equal(1, reports[^1].Fraction);
    }

    [Fact]
    public async Task Rip_failure_explains_an_expired_key()
    {
        var runner = new FakeProcessRunner(_ => (1, ["MSG:5021,260,1,\"This application version is too old. Please download the latest version at http://www.makemkv.com/ or enter a registration key to continue using the current version.\",\"x\""]));
        var ripper = new MakeMkvRipper(runner);

        var ex = await Assert.ThrowsAsync<RipFailedException>(() =>
            ripper.RipTitleAsync("/dev/sr0", 0, _dir, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Contains("beta key", ex.Message);
    }

    [Fact]
    public void Progress_parser_tracks_steps_and_fractions()
    {
        var p = new MakeMkvProgressParser();
        Assert.True(p.Feed("PRGC:5017,0,\"Saving to MKV file\""));
        Assert.True(p.Feed("PRGV:16384,32768,65536"));
        Assert.Equal("Saving to MKV file", p.Step);
        Assert.Equal(0.25, p.Current);
        Assert.Equal(0.5, p.Total);
        Assert.False(p.Feed("TCOUNT:3"));
    }

    private sealed class SyncProgress(Action<RipProgress> a) : IProgress<RipProgress>
    {
        public void Report(RipProgress value) => a(value);
    }

    [Fact]
    public async Task A_region_mismatch_says_what_to_do_and_collapses_repeats()
    {
        const string err = "Error 'Scsi error - ILLEGAL REQUEST:MEDIA REGION CODE IS MISMATCHED TO LOGICAL UNIT REGION' occurred while reading '/VIDEO_TS/VTS_01_1.VOB' at offset '2048'";
        var line = $"MSG:2003,0,3,\"{err}\",\"%1\",\"x\"";
        var runner = new FakeProcessRunner(_ => (1, [line, line, line, "MSG:5010,0,0,\"Failed to open disc\",\"Failed to open disc\""]));
        var ripper = new MakeMkvRipper(runner);

        var ex = await Assert.ThrowsAsync<RipFailedException>(() => ripper.ScanAsync("/dev/sr0", TestContext.Current.CancellationToken));

        Assert.StartsWith("The drive won't read this DVD", ex.Message);
        Assert.Contains("sudo regionset /dev/sr0", ex.Message);
        Assert.Equal(2, ex.Details.Count);
        Assert.EndsWith("(×3)", ex.Details[0]);
    }
}
