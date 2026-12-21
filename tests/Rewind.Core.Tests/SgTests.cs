using Rewind.Core.Drives;

namespace Rewind.Core.Tests;

public class SgTests
{
    private static OpticalDrive Drive(string? sg) =>
        new("/dev/sr0", "MATSHITA BD-MLT UJ272", DriveBus.Usb, DiscMedia.Empty, BurnCapabilities.None) { GenericDevice = sg };

    [Fact]
    public void A_drive_without_an_sg_node_reports_the_modprobe_fix()
    {
        var report = DriveAccess.SgProblem([Drive(null)]);

        Assert.NotNull(report);
        Assert.False(report.CanAccess);
        Assert.Contains("sg kernel module", report.Problem);
        Assert.Contains("sudo modprobe sg", report.Fix);
    }

    [Fact]
    public void A_drive_with_an_sg_node_is_fine()
    {
        Assert.Null(DriveAccess.SgProblem([Drive("/dev/sg1")]));
    }

    [Fact]
    public async Task The_scanner_reads_the_sg_node_from_sysfs()
    {
        var sys = Path.Combine(Path.GetTempPath(), "rewind-sys-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(sys, "sr0", "device", "scsi_generic", "sg3"));
            Directory.CreateDirectory(Path.Combine(sys, "sr1", "device"));
            var scanner = new DriveScanner(new FakeProcessRunner(_ => (1, [])), sys);

            var drives = await scanner.ScanAsync(TestContext.Current.CancellationToken);

            Assert.Equal("/dev/sg3", drives.Single(d => d.Device == "/dev/sr0").GenericDevice);
            Assert.Null(drives.Single(d => d.Device == "/dev/sr1").GenericDevice);
        }
        finally
        {
            Directory.Delete(sys, true);
        }
    }
}
