namespace Rewind.Core.Processes;

/// <summary>What to run: a tool, its arguments and how to start it.</summary>
public sealed record ProcessSpec(string FileName, IReadOnlyList<string> Arguments)
{
    /// <summary>Extra environment variables for the child process.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    public string? WorkingDirectory { get; init; }

    /// <summary>Runs the tool through <c>nice</c> so it yields to the UI and to rips.</summary>
    public bool LowPriority { get; init; }

    public ProcessSpec(string fileName, params string[] arguments)
        : this(fileName, (IReadOnlyList<string>)arguments)
    {
    }

    public override string ToString() =>
        string.Join(' ', new[] { FileName }.Concat(Arguments.Select(Quote)));

    private static string Quote(string a) =>
        a.Length == 0 || a.Any(char.IsWhiteSpace) || a.Contains('"') ? $"\"{a.Replace("\"", "\\\"")}\"" : a;
}

/// <summary>How a finished process ended, with everything it printed.</summary>
public sealed record ProcessResult(int ExitCode, IReadOnlyList<string> StdOut, IReadOnlyList<string> StdErr)
{
    public bool Succeeded => ExitCode == 0;
}
