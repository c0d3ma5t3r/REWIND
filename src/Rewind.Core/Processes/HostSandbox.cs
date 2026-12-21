namespace Rewind.Core.Processes;

/// <summary>
/// Inside a Flatpak, REWIND runs its tools (makemkvcon, mpv, udevadm, eject…) on the host through
/// <c>flatpak-spawn --host</c>, so the bundle works with the tools the user already has installed,
/// the way an AppImage does.
/// </summary>
public static class HostSandbox
{
    /// <summary>True when running inside a Flatpak sandbox.</summary>
    public static bool IsFlatpak { get; } = File.Exists("/.flatpak-info");

    /// <summary>Where the Flatpak keeps the app and the tools it ships (makemkvcon).</summary>
    public const string AppPrefix = "/app/";

    /// <summary>True for a tool that ships inside the sandbox and so runs there, not on the host.</summary>
    public static bool IsBundled(string path) => path.StartsWith(AppPrefix, StringComparison.Ordinal);

    /// <summary>Finds a tool in the Flatpak's own /app/bin.</summary>
    public static string? FindBundled(string fileName)
    {
        if (fileName.Contains('/')) return IsBundled(fileName) && File.Exists(fileName) ? fileName : null;
        var candidate = AppPrefix + "bin/" + fileName;
        return File.Exists(candidate) ? candidate : null;
    }

    /// <summary>
    /// Wraps a command so it runs on the host: <c>flatpak-spawn --host --env=K=V… tool args…</c>.
    /// Environment variables are passed with --env because the host process does not inherit the sandbox's.
    /// </summary>
    /// <param name="tieToApp">
    /// Stop the host process when REWIND exits (flatpak-spawn --watch-bus). False for a player window
    /// that should stay open on its own.
    /// </param>
    public static ProcessSpec ToHost(ProcessSpec spec, bool tieToApp = true)
    {
        var args = new List<string> { "--host" };
        if (tieToApp) args.Add("--watch-bus");
        if (spec.WorkingDirectory is not null) args.Add("--directory=" + spec.WorkingDirectory);
        if (spec.Environment is not null)
            args.AddRange(spec.Environment.Select(kv => $"--env={kv.Key}={kv.Value}"));
        args.Add("--env=LC_ALL=C");
        if (spec.LowPriority) args.AddRange(["nice", "-n", "10"]);
        args.Add(spec.FileName);
        args.AddRange(spec.Arguments);
        return new ProcessSpec("flatpak-spawn", args);
    }
}
