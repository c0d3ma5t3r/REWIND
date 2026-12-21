namespace Rewind.Core.Processes;

/// <summary>
/// The one place REWIND starts child processes. Every wrapped tool goes through it, so all of them
/// get the same cancellation, logging and line-by-line output handling, and services can be tested
/// with a fake runner that replays captured output.
/// </summary>
public interface IProcessRunner
{
    /// <summary>
    /// Runs a process to completion. Each stdout and stderr line is passed to the callbacks as it
    /// arrives. Cancelling the token kills the process and its children and throws
    /// <see cref="OperationCanceledException"/>.
    /// </summary>
    Task<ProcessResult> RunAsync(
        ProcessSpec spec,
        Action<string>? onStdOut = null,
        Action<string>? onStdErr = null,
        CancellationToken cancellationToken = default);

    /// <summary>Starts a process that outlives REWIND's control, such as a player window.</summary>
    void StartDetached(ProcessSpec spec);

    /// <summary>Finds an executable on PATH, or returns an absolute path unchanged if it exists.</summary>
    string? Resolve(string fileName);
}
