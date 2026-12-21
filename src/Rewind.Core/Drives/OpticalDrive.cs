namespace Rewind.Core.Drives;

public enum DriveBus
{
    Unknown,
    Usb,
    Internal,
}

public enum MediaKind
{
    /// <summary>The drive is empty, or the tray is open.</summary>
    None,
    BluRay,
    Dvd,
    Cd,
    /// <summary>Something is in the drive but udev could not say what.</summary>
    Unknown,
}

/// <summary>What a drive can write, from udev's ID_CDROM_* capability flags.</summary>
[Flags]
public enum BurnCapabilities
{
    None = 0,
    CdR = 1 << 0,
    CdRw = 1 << 1,
    DvdR = 1 << 2,
    DvdRw = 1 << 3,
    DvdPlusR = 1 << 4,
    DvdPlusRw = 1 << 5,
    DvdPlusRDl = 1 << 6,
    DvdRDl = 1 << 7,
    BdR = 1 << 8,
    BdRe = 1 << 9,
}

/// <summary>The disc that is in a drive right now.</summary>
public sealed record DiscMedia(MediaKind Kind, bool IsBlank, string? Label)
{
    public static readonly DiscMedia Empty = new(MediaKind.None, false, null);

    /// <summary>A Blu-ray or DVD with content REWIND can scan, play or rip.</summary>
    public bool IsVideoDisc => !IsBlank && Kind is MediaKind.BluRay or MediaKind.Dvd;

    public string Describe() => (Kind, IsBlank) switch
    {
        (MediaKind.None, _) => "No disc",
        (MediaKind.BluRay, true) => "Blank Blu-ray",
        (MediaKind.Dvd, true) => "Blank DVD",
        (MediaKind.Cd, true) => "Blank CD",
        (MediaKind.BluRay, false) => "Blu-ray",
        (MediaKind.Dvd, false) => "DVD",
        (MediaKind.Cd, false) => "CD (not supported)",
        _ => "Unknown disc",
    };
}

/// <summary>An optical drive as udev reports it.</summary>
public sealed record OpticalDrive(
    string Device,
    string Name,
    DriveBus Bus,
    DiscMedia Media,
    BurnCapabilities Capabilities)
{
    /// <summary>
    /// The drive's SCSI generic node, such as /dev/sg1. MakeMKV talks to drives through it, so it needs the
    /// <c>sg</c> kernel module; null when that module is not loaded.
    /// </summary>
    public string? GenericDevice { get; init; }

    public string BusLabel => Bus switch
    {
        DriveBus.Usb => "USB",
        DriveBus.Internal => "Internal",
        _ => "Unknown bus",
    };
}
