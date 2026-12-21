using Rewind.Core.Processes;

namespace Rewind.Core.Tests;

public class HostSandboxTests
{
    [Fact]
    public void Wraps_commands_for_the_host_with_their_environment()
    {
        var spec = new ProcessSpec("mpv", "bd://longest")
        {
            Environment = new Dictionary<string, string> { ["LIBAACS_PATH"] = "libmmbd" },
            LowPriority = true,
        };

        var host = HostSandbox.ToHost(spec);

        Assert.Equal("flatpak-spawn", host.FileName);
        Assert.Equal(["--host", "--watch-bus", "--env=LIBAACS_PATH=libmmbd", "--env=LC_ALL=C", "nice", "-n", "10", "mpv", "bd://longest"], host.Arguments);
        Assert.False(host.LowPriority);
        Assert.Null(host.Environment);
    }

    [Fact]
    public void Detached_players_are_not_tied_to_the_app() =>
        Assert.DoesNotContain("--watch-bus", HostSandbox.ToHost(new ProcessSpec("mpv"), tieToApp: false).Arguments);

    [Fact]
    public async Task Cancelling_stops_a_running_process()
    {
        var runner = new ProcessRunner(runOnHost: false);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var started = DateTime.UtcNow;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.RunAsync(new ProcessSpec("sleep", "30"), cancellationToken: cts.Token));

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Collects_output_lines()
    {
        var runner = new ProcessRunner(runOnHost: false);
        var lines = new List<string>();

        var result = await runner.RunAsync(new ProcessSpec("sh", "-c", "echo one; echo two; echo err >&2"), lines.Add,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(["one", "two"], lines);
        Assert.Equal(["err"], result.StdErr);
    }
}
