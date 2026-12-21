using Rewind.Core.Library;
using Rewind.Core.Playback;
using Rewind.Core.Processes;

namespace Rewind.Core.Tests;

/// <summary>
/// Plays a generated file in the real mpv (no window, no sound) and controls it over IPC. Skipped
/// when mpv or ffmpeg is not installed.
/// </summary>
public class MpvPlayerIntegrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rewind-mpv-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static async Task<bool> WaitFor(Func<bool> condition, int seconds = 10)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            if (condition()) return true;
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        return condition();
    }

    [Fact]
    public async Task Plays_a_file_and_follows_commands()
    {
        var runner = new ProcessRunner();
        Assert.SkipWhen(runner.Resolve("mpv") is null || runner.Resolve("ffmpeg") is null, "mpv or ffmpeg is not installed.");
        var ct = TestContext.Current.CancellationToken;

        Directory.CreateDirectory(_dir);
        var meta = Path.Combine(_dir, "meta.txt");
        await File.WriteAllTextAsync(meta, """
            ;FFMETADATA1
            title=Test Feature
            [CHAPTER]
            TIMEBASE=1/1000
            START=0
            END=4000
            title=Opening
            [CHAPTER]
            TIMEBASE=1/1000
            START=4000
            END=8000
            title=Ending
            """.Replace("            ", ""), ct);
        var file = Path.Combine(_dir, "Test Feature (2020).mkv");
        var made = await runner.RunAsync(new ProcessSpec("ffmpeg", "-v", "error", "-y",
            "-f", "lavfi", "-i", "testsrc2=s=320x240:r=24:d=8", "-f", "lavfi", "-i", "sine=f=440:d=8", "-f", "lavfi", "-i", "sine=f=660:d=8",
            "-i", meta, "-map", "0", "-map", "1", "-map", "2", "-map_metadata", "3", "-map_chapters", "3",
            "-c:v", "mpeg4", "-c:a", "mp2", "-metadata:s:a:0", "language=eng", "-metadata:s:a:1", "language=fra", file), cancellationToken: ct);
        Assert.True(made.Succeeded, string.Join('\n', made.StdErr));

        var details = await new MediaProbe(runner).ProbeAsync(file, ct);
        Assert.NotNull(details);
        Assert.Equal(["eng", "fra"], details.Audio);
        Assert.Equal(2, details.Chapters);

        await using var player = new MpvPlayer(runner) { ExtraArguments = ["--vo=null", "--ao=null", "--pause"] };
        await player.PlayFileAsync(file, ct);

        Assert.True(await WaitFor(() => player.State is { Duration.TotalSeconds: > 7, Chapters.Count: 2, Audio.Count: 2 }), $"{player.State}");
        var s = player.State;
        Assert.True(s.IsRunning);
        Assert.Equal("Test Feature", s.Title);
        Assert.Equal(["Opening", "Ending"], s.Chapters.Select(c => c.Title));
        Assert.True(s.Paused);

        await player.SetChapterAsync(1);
        Assert.True(await WaitFor(() => player.State.Chapter == 1), $"{player.State}");
        await player.SetAudioAsync(2);
        Assert.True(await WaitFor(() => player.State.Audio.Single(a => a.Id == 2).Selected), $"{player.State}");
        await player.SetVolumeAsync(55);
        Assert.True(await WaitFor(() => Math.Abs(player.State.Volume - 55) < 0.1), $"{player.State}");
        await player.TogglePauseAsync();
        Assert.True(await WaitFor(() => !player.State.Paused), $"{player.State}");

        await player.QuitAsync();
        Assert.False(player.State.IsRunning);
    }
}
