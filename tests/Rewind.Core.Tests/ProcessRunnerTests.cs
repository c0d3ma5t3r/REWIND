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
}
