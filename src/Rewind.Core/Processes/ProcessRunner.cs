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

        var outKeep = onStdOut is null ? null : spec.KeepLastLines;
        var errKeep = onStdErr is null ? null : spec.KeepLastLines;
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) { outDone.TrySetResult(); return; }
            Keep(stdout, e.Data, outKeep);
            onStdOut?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) { errDone.TrySetResult(); return; }
            Keep(stderr, e.Data, errKeep);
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
        return new ProcessResult(process.ExitCode, Tail(stdout, outKeep), Tail(stderr, errKeep));
    }

    /// <summary>Adds a line, then drops the oldest ones past <paramref name="max"/> (in batches, so it stays cheap).</summary>
    private static void Keep(List<string> lines, string line, int? max)
    {
        lock (lines)
        {
            if (max is <= 0) return;
            lines.Add(line);
            if (max is { } limit && lines.Count >= limit * 2) lines.RemoveRange(0, lines.Count - limit);
        }
    }

    private static string[] Tail(List<string> lines, int? max)
    {
        lock (lines)
            return max is { } m && lines.Count > m ? lines.Skip(lines.Count - Math.Max(0, m)).ToArray() : lines.ToArray();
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

    /// <summary>
    /// <c>systemd-run --user --scope</c> runs the command in the same process (so its output and its
    /// process id stay the same), inside a new cgroup with these weights. The default weight is 100.
    /// </summary>
    internal static readonly string[] BackgroundScopeArgs =
        ["--user", "--scope", "--quiet", "--collect", "-p", "CPUWeight=1", "-p", "IOWeight=1", "--"];

    /// <summary>systemd-run's path, when a user systemd session will start scopes; else null (plain nice).</summary>
    private static readonly Lazy<string?> BackgroundScope = new(FindBackgroundScope);

    private static string? FindBackgroundScope()
    {
        if (Environment.GetEnvironmentVariable("REWIND_NO_SCOPE") is "1") return null;
        var systemdRun = new[] { "/usr/bin/systemd-run", "/bin/systemd-run" }.FirstOrDefault(File.Exists);
        if (systemdRun is null) return null;
        try
        {
            var psi = new ProcessStartInfo(systemdRun) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in BackgroundScopeArgs) psi.ArgumentList.Add(a);
            psi.ArgumentList.Add("true");
            using var p = Process.Start(psi);
            if (p is null) return null;
            if (!p.WaitForExit(3000)) { try { p.Kill(); } catch (InvalidOperationException) { } return null; }
            return p.ExitCode == 0 ? systemdRun : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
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
            // nice alone only ranks REWIND's own processes: desktops share the CPU per app (one cgroup
            // each), so an x265 encode at nice 10 could still take half the CPU from a game. A scope
            // with the lowest CPU and disk weight makes it give way to every other app.
            if (BackgroundScope.Value is { } systemdRun)
            {
                psi.FileName = systemdRun;
                foreach (var a in BackgroundScopeArgs) psi.ArgumentList.Add(a);
                psi.ArgumentList.Add("nice");
            }
            else psi.FileName = "nice";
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
