using Rewind.Core.Processes;

namespace Rewind.Core.Tests;

/// <summary>Replays canned output instead of starting real tools.</summary>
internal sealed class FakeProcessRunner : IProcessRunner
{
    private readonly Func<ProcessSpec, (int ExitCode, string[] StdOut)> _handler;

    public FakeProcessRunner(Func<ProcessSpec, (int, string[])> handler) => _handler = handler;

    public List<ProcessSpec> Calls { get; } = new();

    public Task<ProcessResult> RunAsync(ProcessSpec spec, Action<string>? onStdOut = null, Action<string>? onStdErr = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Calls.Add(spec);
        var (code, lines) = _handler(spec);
        foreach (var line in lines) onStdOut?.Invoke(line);
        return Task.FromResult(new ProcessResult(code, lines, Array.Empty<string>()));
    }

    public void StartDetached(ProcessSpec spec) => Calls.Add(spec);

    public string? Resolve(string fileName) => "/usr/bin/" + Path.GetFileName(fileName);

    public static string[] Fixture(string name) => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
}
