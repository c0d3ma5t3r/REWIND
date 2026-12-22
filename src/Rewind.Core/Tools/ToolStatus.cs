using System.Text.RegularExpressions;
using Rewind.Core.Processes;

namespace Rewind.Core.Tools;

/// <summary>One wrapped tool, as found on this system.</summary>
public sealed record ToolStatus(string Name, string? Path, string? Version)
{
    public bool Found => Path is not null;

    /// <summary>A tool the current settings don't use (HandBrakeCLI while rips are lossless only): never reported missing.</summary>
    public bool NotNeededYet { get; init; }

    public string Summary => Found ? $"{Name} {Version ?? "found"}" : NotNeededYet ? $"{Name}: not needed for lossless rips" : $"{Name} missing";

    /// <summary>Whether the status bar should list it as missing.</summary>
    public bool IsMissing => !Found && !NotNeededYet;
}

/// <summary>Finds wrapped tools and reads their versions from their own output.</summary>
public static partial class ToolProbe
{
    public static async Task<ToolStatus> ProbeAsync(
        IProcessRunner runner, string name, string executable, string versionArg, Regex versionPattern,
        CancellationToken cancellationToken = default)
    {
        var path = runner.Resolve(executable);
        if (path is null) return new ToolStatus(name, null, null);
        try
        {
            var result = await runner.RunAsync(new ProcessSpec(path, versionArg), cancellationToken: cancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            var version = result.StdOut.Concat(result.StdErr)
                .Select(l => versionPattern.Match(l))
                .FirstOrDefault(m => m.Success)?.Groups[1].Value;
            return new ToolStatus(name, path, version);
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new ToolStatus(name, path, null);
        }
    }

    /// <summary>"mpv 0.42.0 Copyright ..." or "mpv v0.42.0-dirty ...".</summary>
    [GeneratedRegex(@"^mpv v?([0-9][0-9A-Za-z.\-+]*)")]
    public static partial Regex MpvVersion();

    /// <summary>"HandBrake 1.11.2".</summary>
    [GeneratedRegex(@"^HandBrake ([0-9][0-9A-Za-z.\-+]*)")]
    public static partial Regex HandBrakeVersion();

    /// <summary>"ffprobe version 7.1.1 Copyright ..." or "ffprobe version n7.1".</summary>
    [GeneratedRegex(@"^ffprobe version n?([0-9][0-9A-Za-z.\-+~]*)")]
    public static partial Regex FfprobeVersion();
}
