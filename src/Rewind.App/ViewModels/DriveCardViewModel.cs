using CommunityToolkit.Mvvm.ComponentModel;
using Rewind.Core.Discs;
using Rewind.Core.Drives;
using Rewind.Core.Storage;

namespace Rewind.App.ViewModels;

/// <summary>One drive on the Drives screen.</summary>
public sealed partial class DriveCardViewModel : ObservableObject
{
    public DriveCardViewModel(OpticalDrive drive) => Drive = drive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Device), nameof(BusLabel), nameof(IsUsb), nameof(MediaText), nameof(Detail), nameof(IsBlank))]
    public partial OpticalDrive Drive { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Detail))]
    public partial DiscInfo? Disc { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public string Name => Drive.Name;
    public string Device => Drive.Device;
    public string BusLabel => Drive.BusLabel;
    public bool IsUsb => Drive.Bus == DriveBus.Usb;
    public bool IsBlank => Drive.Media.IsBlank;
    public string MediaText => Drive.Media.Describe();

    public string Detail
    {
        get
        {
            if (Drive.Media.Kind == MediaKind.None) return "Insert a disc";
            if (Drive.Media.IsBlank) return "Ready to burn";
            if (Disc is { } d)
                return $"{d.DisplayName} · {FreeSpace.Format(d.Titles.Sum(t => t.SizeBytes))} · {d.Titles.Count} titles";
            return Drive.Media.Label ?? "Reading…";
        }
    }
}
