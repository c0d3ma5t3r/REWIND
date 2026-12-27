using CommunityToolkit.Mvvm.ComponentModel;
using Rewind.Core.Discs;
using Rewind.Core.Drives;
using Rewind.Core.Storage;

namespace Rewind.App.ViewModels;

/// <summary>One drive on the Drives screen.</summary>
public sealed partial class DriveCardViewModel : ObservableObject
{
    public DriveCardViewModel(OpticalDrive drive) => Drive = drive;

    /// <summary>Counts up with each look at the drives that found a new disc, so discs can be put in the order they went in.
    /// Discs found together share a number.</summary>
    public int InsertedAt { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Device), nameof(BusLabel), nameof(IsUsb), nameof(MediaText), nameof(Headline), nameof(Subline), nameof(Place), nameof(IsBlank), nameof(IsBlankOrEmpty))]
    public partial OpticalDrive Drive { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Headline), nameof(Subline))]
    public partial DiscInfo? Disc { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    public partial bool IsScanning { get; set; }

    [ObservableProperty]
    public partial string? ScanError { get; set; }

    [ObservableProperty]
    public partial string? ScanDetails { get; set; }

    /// <summary>What the rip queue is doing with this drive, such as "Ripping 42%" or "Done: insert the next disc".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQueueStatus))]
    public partial string? QueueStatus { get; set; }

    public bool HasQueueStatus => QueueStatus is not null;

    /// <summary>Set when auto-rip skipped this disc as already ripped: rips it anyway.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRipAgain))]
    public partial Action? RipAgain { get; set; }

    public bool CanRipAgain => RipAgain is not null;

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void DoRipAgain() => RipAgain?.Invoke();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRipping))]
    public partial double QueuePercent { get; set; }

    public bool IsRipping => QueuePercent > 0;

    public string Name => Drive.Name;
    public string Device => Drive.Device;
    public string BusLabel => Drive.BusLabel;
    public bool IsUsb => Drive.Bus == DriveBus.Usb;
    public bool IsBlank => Drive.Media.IsBlank;
    public bool IsBlankOrEmpty => IsBlank || Drive.Media.Kind == MediaKind.None;
    public string MediaText => Drive.Media.Describe();

    /// <summary>"/dev/sr0 · USB".</summary>
    public string Place => $"{Device} · {BusLabel}";

    /// <summary>The disc's name, or what is in the drive.</summary>
    public string Headline => Drive.Media.IsBlank || Drive.Media.Kind == MediaKind.None
        ? MediaText
        : Disc?.DisplayName ?? Drive.Media.Label ?? MediaText;

    public string Subline
    {
        get
        {
            if (Drive.Media.Kind == MediaKind.None) return "Insert a disc";
            if (Drive.Media.IsBlank) return "Ready to burn";
            if (Disc is { } d)
                return $"{MediaText} · {FreeSpace.Format(d.Titles.Sum(t => t.SizeBytes))}";
            return MediaText;
        }
    }
}
