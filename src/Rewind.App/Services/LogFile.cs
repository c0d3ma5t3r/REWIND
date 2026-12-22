using System.Diagnostics;
using Rewind.Core.Settings;

namespace Rewind.App.Services;

/// <summary>
/// REWIND's log on disk, ~/.local/state/rewind/rewind.log (the previous run's in rewind.log.1), so a
/// problem that leaves no window to look at, such as a blank window, can still be read afterwards.
/// Holds the app log, Avalonia's warnings and errors, and any unhandled exception.
/// </summary>
public static class LogFile
{
    private static readonly object Gate = new();
    private static StreamWriter? _writer;
    private static int _lines;

    /// <summary>About 10 MB; then the log starts over, keeping the full one as rewind.log.1.</summary>
    private const int MaxLines = 100_000;

    public static string Path { get; } = System.IO.Path.Combine(XdgPaths.StateHome, "rewind", "rewind.log");

    public static void Start(string version)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            if (File.Exists(Path)) File.Move(Path, Path + ".1", overwrite: true);
            _writer = new StreamWriter(new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        // Avalonia's LogToTrace and AppLog both write to Trace.
        Trace.Listeners.Add(new Listener());
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write($"Unhandled exception: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => Write($"Unobserved task exception: {e.Exception}");
        Write($"REWIND {version} started · {Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")} {Environment.GetEnvironmentVariable("XDG_SESSION_TYPE")}");
    }

    public static void Write(string line)
    {
        lock (Gate)
        {
            if (_writer is null) return;
            try
            {
                if (++_lines > MaxLines)
                {
                    _writer.Dispose();
                    File.Move(Path, Path + ".1", overwrite: true);
                    _writer = new StreamWriter(new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
                    _lines = 1;
                }
                _writer.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
            }
        }
    }

    private sealed class Listener : TraceListener
    {
        public override void Write(string? message) { }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrEmpty(message)) LogFile.Write(message);
        }
    }
}
