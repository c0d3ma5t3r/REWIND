using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Rewind.App.Services;
using Rewind.Core.Discs;
using Rewind.Core.Drives;
using Rewind.Core.Ripping;

namespace Rewind.App.ViewModels;

/// <summary>
/// The drives, which one is selected, and the scanned titles of its disc. Shared by the Drives and
/// Rip screens. Each disc is scanned once after it is inserted and the result is cached.
/// </summary>
public sealed partial class DiscSession : ObservableObject
{
    private readonly AppServices _services;
    private readonly Dictionary<string, (DiscMedia Media, DiscInfo Disc)> _cache = new();
    private CancellationTokenSource? _scanCts;
    private Task? _scanTask;
    private string? _scanDevice;
    private DiscMedia? _scanMedia;

    public DiscSession(AppServices services)
    {
        _services = services;
        _services.DriveMonitor.DrivesChanged += drives => Dispatcher.UIThread.Post(() => Apply(drives));
    }

    public ObservableCollection<DriveCardViewModel> Drives { get; } = new();

    /// <summary>Titles of the selected disc; titles under the minimum length are hidden unless asked for.</summary>
    public ObservableCollection<TitleRowViewModel> VisibleTitles { get; } = new();

    public IReadOnlyList<TitleRowViewModel> AllTitles { get; private set; } = Array.Empty<TitleRowViewModel>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectedIsVideo), nameof(SelectedIsBlank))]
    public partial DriveCardViewModel? Selected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDisc), nameof(HiddenCount), nameof(DiscName))]
    public partial DiscInfo? Disc { get; set; }

    [ObservableProperty]
    public partial bool IsScanning { get; set; }

    [ObservableProperty]
    public partial string? ScanError { get; set; }

    /// <summary>makemkvcon's own messages from a failed scan, for troubleshooting.</summary>
    [ObservableProperty]
    public partial string? ScanDetails { get; set; }

    [ObservableProperty]
    public partial bool ShowShortTitles { get; set; }

    /// <summary>Raised after the title list is rebuilt, so the Rip screen can refresh its preview.</summary>
    public event Action? TitlesChanged;

    public bool HasSelection => Selected is not null;
    public bool SelectedIsVideo => Selected?.Drive.Media.IsVideoDisc == true;
    public bool SelectedIsBlank => Selected?.Drive.Media.IsBlank == true;
    public bool HasDisc => Disc is not null;
    public int HiddenCount => AllTitles.Count(t => t.IsShort);
    public string DiscName => Disc?.DisplayName ?? Selected?.Drive.Media.Label ?? "disc";

    public string DrivesSummary
    {
        get
        {
            if (Drives.Count == 0) return "No optical drives";
            var usb = Drives.Count(d => d.IsUsb);
            return $"{Drives.Count} drive{(Drives.Count == 1 ? "" : "s")} ({usb} USB, {Drives.Count - usb} internal)";
        }
    }

    public void Select(DriveCardViewModel card)
    {
        if (Selected is not null) Selected.IsSelected = false;
        Selected = card;
        card.IsSelected = true;
        LoadDiscFor(card);
    }

    public Task RescanDiscAsync()
    {
        if (Selected is null) return Task.CompletedTask;
        _cache.Remove(Selected.Device);
        return ScanAsync(Selected);
    }

    partial void OnShowShortTitlesChanged(bool value) => RebuildVisible();

    private void Apply(IReadOnlyList<OpticalDrive> drives)
    {
        // Update cards in place so selection and scroll position survive a rescan.
        foreach (var gone in Drives.Where(c => drives.All(d => d.Device != c.Device)).ToList())
        {
            Drives.Remove(gone);
            _cache.Remove(gone.Device);
            if (gone == Selected) { Selected = null; SetDisc(null); }
        }

        foreach (var drive in drives)
        {
            var card = Drives.FirstOrDefault(c => c.Device == drive.Device);
            if (card is null)
            {
                card = new DriveCardViewModel(drive);
                Drives.Add(card);
            }
            else if (card.Drive != drive)
            {
                var mediaChanged = card.Drive.Media != drive.Media;
                card.Drive = drive;
                if (mediaChanged)
                {
                    _cache.Remove(drive.Device);
                    card.Disc = null;
                }
                if (mediaChanged && card == Selected) LoadDiscFor(card);
            }

            // Scan a newly inserted video disc once, in the background.
            if (drive.Media.IsVideoDisc && !_cache.ContainsKey(drive.Device) && card.Disc is null && !IsScanning)
                _ = ScanAsync(card, select: false);
        }

        if (Selected is null && Drives.Count > 0)
            Select(Drives.FirstOrDefault(d => d.Drive.Media.IsVideoDisc) ?? Drives[0]);

        OnPropertyChanged(nameof(DrivesSummary));
        OnPropertyChanged(nameof(SelectedIsVideo));
        OnPropertyChanged(nameof(SelectedIsBlank));
    }

    private void LoadDiscFor(DriveCardViewModel card)
    {
        ScanError = null;
        ScanDetails = null;
        if (_cache.TryGetValue(card.Device, out var cached) && cached.Media == card.Drive.Media)
        {
            SetDisc(cached.Disc);
            return;
        }
        SetDisc(null);
        if (card.Drive.Media.IsVideoDisc) _ = ScanAsync(card);
    }

    /// <summary>
    /// Scans the card's disc. Only one makemkvcon scan runs at a time: a request for the disc already being
    /// scanned joins that scan, and a scan of another disc waits until the previous makemkvcon has exited.
    /// Two makemkvcon processes opening the same drive make the second fail with "Failed to open disc".
    /// </summary>
    private Task ScanAsync(DriveCardViewModel card, bool select = true)
    {
        if (_scanTask is { IsCompleted: false } running && _scanDevice == card.Device && _scanMedia == card.Drive.Media)
            return running;
        _scanCts?.Cancel();
        var previous = _scanTask ?? Task.CompletedTask;
        var cts = _scanCts = new CancellationTokenSource();
        _scanDevice = card.Device;
        _scanMedia = card.Drive.Media;
        return _scanTask = RunScanAsync(card, select, previous, cts);
    }

    private async Task RunScanAsync(DriveCardViewModel card, bool select, Task previous, CancellationTokenSource cts)
    {
        var media = card.Drive.Media;
        IsScanning = true;
        if (card == Selected) { ScanError = null; ScanDetails = null; }
        try
        {
            try { await previous; }
            catch (Exception) { }

            DiscInfo disc;
            try
            {
                disc = await _services.Ripper.ScanAsync(card.Device, cts.Token);
            }
            catch (RipFailedException)
            {
                // A drive can still be spinning up right after udev reports the disc; try once more.
                await Task.Delay(RetryDelay, cts.Token);
                disc = await _services.Ripper.ScanAsync(card.Device, cts.Token);
            }
            _cache[card.Device] = (media, disc);
            card.Disc = disc;
            if (card == Selected) SetDisc(disc);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (card == Selected || select)
            {
                ScanError = DescribeScanFailure(card.Drive, ex);
                ScanDetails = ex is RipFailedException { Details.Count: > 0 } rf
                    ? "makemkvcon said:\n" + string.Join('\n', rf.Details.TakeLast(12))
                    : null;
            }
        }
        finally
        {
            if (_scanCts == cts) IsScanning = false;
        }
    }

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    /// <summary>Puts the likely cause first: a missing sg module explains "Failed to open disc".</summary>
    internal static string DescribeScanFailure(OpticalDrive drive, Exception ex) =>
        DriveAccess.SgProblem([drive]) is { } sg ? $"{sg.Problem} {sg.Fix}" : ex.Message;

    private void SetDisc(DiscInfo? disc)
    {
        Disc = disc;
        var minLength = TimeSpan.FromMinutes(_services.Settings.MinTitleMinutes);
        var mainId = disc?.MainFeature?.Id;
        AllTitles = disc?.Titles.Select(t => new TitleRowViewModel(t, t.Id == mainId, t.Duration < minLength)).ToList()
                    ?? (IReadOnlyList<TitleRowViewModel>)Array.Empty<TitleRowViewModel>();
        RebuildVisible();
        OnPropertyChanged(nameof(HiddenCount));
    }

    private void RebuildVisible()
    {
        VisibleTitles.Clear();
        foreach (var t in AllTitles.Where(t => ShowShortTitles || !t.IsShort)) VisibleTitles.Add(t);
        TitlesChanged?.Invoke();
    }
}
