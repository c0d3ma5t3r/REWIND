namespace Rewind.Core.Processes;

/// <summary>What to run: a tool, its arguments and how to start it.</summary>
public sealed record ProcessSpec(string FileName, IReadOnlyList<string> Arguments)
{
    /// <summary>Extra environment variables for the child process.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    public string? WorkingDirectory { get; init; }

    /// <summary>Runs the tool through <c>nice</c> so it yields to the UI and to rips.</summary>
    public bool LowPriority { get; init; }

    /// <summary>
    /// When set, a stream that has a line handler keeps only its last this-many lines in the
    /// <see cref="ProcessResult"/>. For tools that print millions of lines (ffprobe's frame list prints
    /// 1,200 lines a second of TrueHD sound), so their output is read once and not held in memory.
    /// Null keeps every line.
    /// </summary>
    public int? KeepLastLines { get; init; }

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
