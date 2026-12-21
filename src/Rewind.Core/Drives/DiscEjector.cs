using Rewind.Core.Processes;

namespace Rewind.Core.Drives;

/// <summary>Opens a drive's tray with util-linux <c>eject</c>, run on the host inside the Flatpak.</summary>
public static class DiscEjector
{
    /// <summary>Returns null when the tray opened, otherwise what went wrong.</summary>
    public static async Task<string?> EjectAsync(IProcessRunner runner, string device, CancellationToken cancellationToken = default)
    {
        var eject = runner.Resolve("eject");
        if (eject is null) return "The eject command was not found (package: eject or util-linux).";
        var result = await runner.RunAsync(new ProcessSpec(eject, device), cancellationToken: cancellationToken).ConfigureAwait(false);
        return result.Succeeded ? null : $"Could not eject {device}: {string.Join(' ', result.StdErr)}".TrimEnd();
    }
}
