using Rewind.Core.Processes;

namespace Rewind.Core.Desktop;

/// <summary>
/// Shows a desktop notification (the freedesktop Notifications service that Cinnamon, GNOME, KDE and
/// others provide), so it shows even when REWIND is minimised: with <c>notify-send</c>, or with
/// <c>gdbus</c> where libnotify's tool isn't installed.
/// </summary>
public static class DesktopNotifier
{
    /// <summary>
    /// Returns null when it was shown, otherwise why not. Never throws. Low urgency, so desktops that
    /// hold back notifications over a fullscreen game or film do so. Transient, so it goes away once
    /// shown instead of piling up in the desktop's notification list and count (Cinnamon's
    /// notifications applet still counted one whose popup was held back over a fullscreen game).
    /// </summary>
    public static async Task<string?> NotifyAsync(IProcessRunner runner, string title, string body, CancellationToken cancellationToken = default)
    {
        try
        {
            if (runner.Resolve("notify-send") is { } notifySend)
            {
                var r = await runner.RunAsync(new ProcessSpec(notifySend, "--app-name=REWIND", "--icon=media-optical", "--urgency=low", "--hint=boolean:transient:true", title, body),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (r.Succeeded) return null;
            }
            if (runner.Resolve("gdbus") is { } gdbus)
            {
                var r = await runner.RunAsync(new ProcessSpec(gdbus, "call", "--session",
                    "--dest=org.freedesktop.Notifications", "--object-path=/org/freedesktop/Notifications",
                    "--method=org.freedesktop.Notifications.Notify",
                    // Typed empty actions, low-urgency and transient hints; a timeout of -1 would be read as an option, so 8 seconds.
                    "REWIND", "0", "media-optical", title, body, "@as []", "{'urgency': <byte 0>, 'transient': <true>}", "8000"), cancellationToken: cancellationToken).ConfigureAwait(false);
                if (r.Succeeded) return null;
                return $"Could not show a desktop notification: {string.Join(' ', r.StdErr)}".TrimEnd();
            }
            return "Could not show a desktop notification: neither notify-send (package libnotify-bin) nor gdbus was found.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return $"Could not show a desktop notification: {ex.Message}";
        }
    }
}
