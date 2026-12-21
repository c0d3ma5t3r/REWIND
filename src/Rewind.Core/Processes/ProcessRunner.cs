using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Rewind.Core.Processes;

public sealed partial class ProcessRunner : IProcessRunner
{
    private const int SIGTERM = 15;
    private readonly Action<string>? _log;

    /// <param name="log">Receives one line per started and finished command, for the app log.</param>
    public ProcessRunner(Action<string>? log = null) => _log = log;

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int SysKill(int pid, int signal);

    public async Task<ProcessResult> RunAsync(
        ProcessSpec spec,
        Action<string>? onStdOut = null,
        Action<string>? onStdErr = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stdout = new List<string>();
        var stderr = new List<string>();
        using var process = new Process { StartInfo = BuildStartInfo(spec, redirect: true), EnableRaisingEvents = true };

        var outDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) { outDone.TrySetResult(); return; }
            lock (stdout) stdout.Add(e.Data);
            onStdOut?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) { errDone.TrySetResult(); return; }
            lock (stderr) stderr.Add(e.Data);
            onStdErr?.Invoke(e.Data);
        };

        _log?.Invoke($"$ {spec}");
        if (!process.Start())
            throw new InvalidOperationException($"Could not start {spec.FileName}.");

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await StopAsync(process).ConfigureAwait(false);
            _log?.Invoke($"cancelled: {spec.FileName}");
            throw;
        }

        // WaitForExitAsync returns once the process exits; wait for the last buffered lines too.
        await Task.WhenAll(outDone.Task, errDone.Task).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None)
            .ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);

        _log?.Invoke($"exit {process.ExitCode}: {spec.FileName}");
        lock (stdout) lock (stderr)
            return new ProcessResult(process.ExitCode, stdout.ToArray(), stderr.ToArray());
    }

    public void StartDetached(ProcessSpec spec)
    {
        _log?.Invoke($"$ {spec} &");
        using var process = Process.Start(BuildStartInfo(spec, redirect: false))
            ?? throw new InvalidOperationException($"Could not start {spec.FileName}.");
    }

    public string? Resolve(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        if (fileName.Contains('/'))
            return File.Exists(fileName) ? Path.GetFullPath(fileName) : null;

        var path = Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin";
        foreach (var dir in path.Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, fileName);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static ProcessStartInfo BuildStartInfo(ProcessSpec spec, bool redirect)
    {
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardOutput = redirect,
            RedirectStandardError = redirect,
            RedirectStandardInput = false,
            CreateNoWindow = true,
        };

        if (spec.LowPriority)
        {
            psi.FileName = "nice";
            psi.ArgumentList.Add("-n");
            psi.ArgumentList.Add("10");
            psi.ArgumentList.Add(spec.FileName);
        }
        else
        {
            psi.FileName = spec.FileName;
        }

        foreach (var arg in spec.Arguments) psi.ArgumentList.Add(arg);
        if (spec.WorkingDirectory is not null) psi.WorkingDirectory = spec.WorkingDirectory;
        if (spec.Environment is not null)
            foreach (var (key, value) in spec.Environment) psi.Environment[key] = value;

        // Tools parse more predictably in the C locale (decimal points, English messages).
        psi.Environment["LC_ALL"] = "C";
        return psi;
    }

    /// <summary>
    /// Asks the process to stop with SIGTERM first, so makemkvcon can close its files, then kills it after 3 seconds.
    /// </summary>
    private static async Task StopAsync(Process process)
    {
        try
        {
            if (process.HasExited) return;
            if (OperatingSystem.IsLinux()) SysKill(process.Id, SIGTERM);
            using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
        }
        TryKill(process);
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
    }
}
