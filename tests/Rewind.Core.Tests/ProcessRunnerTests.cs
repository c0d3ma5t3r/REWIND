using Rewind.Core.Processes;

namespace Rewind.Core.Tests;

public class ProcessRunnerTests
{
    [Fact]
    public async Task Cancelling_stops_a_running_process()
    {
        var runner = new ProcessRunner();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var started = DateTime.UtcNow;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.RunAsync(new ProcessSpec("sleep", "30"), cancellationToken: cts.Token));

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Collects_output_lines()
    {
        var runner = new ProcessRunner();
        var lines = new List<string>();

        var result = await runner.RunAsync(new ProcessSpec("sh", "-c", "echo one; echo two; echo err >&2"), lines.Add,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(["one", "two"], lines);
        Assert.Equal(["err"], result.StdErr);
    }

    [Fact]
    public async Task Keeps_only_the_last_lines_of_streamed_output_when_asked()
    {
        var runner = new ProcessRunner();
        var seen = 0;

        var result = await runner.RunAsync(
            new ProcessSpec("sh", "-c", "seq 1 100000; echo bad >&2; echo worse >&2") { KeepLastLines = 3 },
            _ => seen++, _ => { },
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(100000, seen);
        Assert.Equal(["99998", "99999", "100000"], result.StdOut);
        Assert.Equal(["bad", "worse"], result.StdErr);
    }

    [Fact]
    public async Task Keeps_every_line_of_a_stream_without_a_handler()
    {
        var runner = new ProcessRunner();

        var result = await runner.RunAsync(new ProcessSpec("seq", "1", "10") { KeepLastLines = 0 },
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(10, result.StdOut.Count);
    }

    [Fact]
    public async Task Runs_a_low_priority_tool_with_its_output()
    {
        // With a user systemd session this goes through systemd-run --scope; without one (as in CI), plain nice.
        var result = await new ProcessRunner().RunAsync(new ProcessSpec("sh", "-c", "echo hi; exit 3") { LowPriority = true },
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(3, result.ExitCode);
        Assert.Equal(["hi"], result.StdOut);
    }

    [Fact]
    public void The_background_scope_has_the_lowest_weights()
    {
        Assert.Contains("CPUWeight=1", ProcessRunner.BackgroundScopeArgs);
        Assert.Contains("IOWeight=1", ProcessRunner.BackgroundScopeArgs);
        Assert.Equal("--", ProcessRunner.BackgroundScopeArgs[^1]);
    }
}
