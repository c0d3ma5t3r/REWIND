using Rewind.Core.Desktop;

namespace Rewind.Core.Tests;

public class DesktopNotifierTests
{
    [Fact]
    public async Task Uses_notify_send_and_falls_back_to_gdbus()
    {
        var ok = new FakeProcessRunner(_ => (0, []));
        Assert.Null(await DesktopNotifier.NotifyAsync(ok, "D1 is read", "Insert the next disc."));
        var call = Assert.Single(ok.Calls);
        Assert.Equal("/usr/bin/notify-send", call.FileName);
        Assert.Equal(["--app-name=REWIND", "--icon=media-optical", "--urgency=low", "--hint=boolean:transient:true", "D1 is read", "Insert the next disc."], call.Arguments);

        var noNotifySend = new FakeProcessRunner(spec => (spec.FileName.EndsWith("notify-send", StringComparison.Ordinal) ? 1 : 0, []));
        Assert.Null(await DesktopNotifier.NotifyAsync(noNotifySend, "D1 is read", "Insert the next disc."));
        Assert.Equal("/usr/bin/gdbus", noNotifySend.Calls[^1].FileName);
        Assert.Contains("org.freedesktop.Notifications.Notify", string.Join(' ', noNotifySend.Calls[^1].Arguments));
        Assert.Contains("{'urgency': <byte 0>, 'transient': <true>}", noNotifySend.Calls[^1].Arguments);
        // No argument may look like an option to gdbus (it rejected "-1" as the timeout).
        Assert.DoesNotContain(noNotifySend.Calls[^1].Arguments.Skip(5), a => a.StartsWith('-'));
    }
}
