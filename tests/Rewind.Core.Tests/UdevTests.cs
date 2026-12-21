using Rewind.Core.Drives;

namespace Rewind.Core.Tests;

public class UdevTests
{
    private static OpticalDrive Load(string fixture, string device) =>
        UdevProperties.ToDrive(device, UdevProperties.Parse(FakeProcessRunner.Fixture(fixture)));

    [Fact]
    public void Usb_drive_with_a_bluray()
    {
        var d = Load("udev-usb-bluray.txt", "/dev/sr0");
        Assert.Equal("ASUS BW-16D1X-U", d.Name);
        Assert.Equal(DriveBus.Usb, d.Bus);
        Assert.Equal(new DiscMedia(MediaKind.BluRay, false, "SAMPLE_FEATURE"), d.Media);
        Assert.True(d.Media.IsVideoDisc);
        Assert.True(d.Capabilities.HasFlag(BurnCapabilities.BdR | BurnCapabilities.BdRe | BurnCapabilities.DvdPlusRDl));
    }

    [Fact]
    public void Internal_drive_with_a_blank_bdr()
    {
        var d = Load("udev-sata-blank-bdr.txt", "/dev/sr1");
        Assert.Equal("HL-DT-ST BD-RE WH16NS60", d.Name);
        Assert.Equal(DriveBus.Internal, d.Bus);
        Assert.Equal(MediaKind.BluRay, d.Media.Kind);
        Assert.True(d.Media.IsBlank);
        Assert.False(d.Media.IsVideoDisc);
        Assert.Equal("Blank Blu-ray", d.Media.Describe());
    }

    [Fact]
    public void Usb_bridge_reporting_scsi_is_still_usb_and_empty()
    {
        var d = Load("udev-empty-dvd-drive.txt", "/dev/sr2");
        Assert.Equal(DriveBus.Usb, d.Bus);
        Assert.Equal(DiscMedia.Empty, d.Media);
        Assert.Equal("DVD RW DRIVE", d.Name);
    }

    [Fact]
    public void Drives_with_the_same_properties_are_equal_so_the_monitor_can_skip_no_op_scans()
    {
        Assert.Equal(Load("udev-usb-bluray.txt", "/dev/sr0"), Load("udev-usb-bluray.txt", "/dev/sr0"));
    }

    [Theory]
    [InlineData("root:x:0:\ncdrom:x:24:clark", "cdrom")]
    [InlineData("root:x:0:\noptical:x:93:", "optical")]
    [InlineData("root:x:0:", "cdrom")]
    public void Picks_the_distro_drive_group(string groups, string expected) =>
        Assert.Equal(expected, DriveAccess.PickGroup(groups.Split('\n')));
}
