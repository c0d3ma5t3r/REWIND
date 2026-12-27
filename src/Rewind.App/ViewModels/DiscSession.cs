using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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
    private readonly Dictionary<string, CancellationTokenSource> _scans = new();
    private readonly Dictionary<string, Task> _lastScan = new();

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
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectedIsVideo), nameof(SelectedIsOther))]
    public partial DriveCardViewModel? Selected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDisc), nameof(HiddenCount), nameof(DiscName), nameof(DiscSummary))]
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

    /// <summary>Raised on the UI thread when any drive's disc has been scanned, for batch ripping.</summary>
    public event Action<DriveCardViewModel, DiscInfo>? DiscScanned;

    /// <summary>Raised on the UI thread when a drive's scan ended without a result: it failed, or the disc was taken out.</summary>
    public event Action<DriveCardViewModel>? ScanEnded;

    private int _looks;

    public bool HasSelection => Selected is not null;
    public bool SelectedIsVideo => Selected?.Drive.Media.IsVideoDisc == true;
    /// <summary>The selected drive is empty, or its disc is blank or not a video disc.</summary>
    public bool SelectedIsOther => Selected is not null && !SelectedIsVideo;
    public bool HasDisc => Disc is not null;
    public int HiddenCount => AllTitles.Count(t => t.IsShort);
    public string DiscName => Disc?.DisplayName ?? Selected?.Drive.Media.Label ?? "disc";

    /// <summary>"Blu-ray, 1:53:08 main feature, 3 titles".</summary>
    public string? DiscSummary => Disc is { } d
        ? $"{Selected?.MediaText}, "
          + (AllTitles.FirstOrDefault(t => t.IsMain) is { } main ? $"{main.Length} main feature, " : "")
          + $"{d.Titles.Count} title{(d.Titles.Count == 1 ? "" : "s")}"
        : Selected?.MediaText;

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
        if (Selected is null || _services.RipQueue.IsDriveBusy(Selected.Device)) return Task.CompletedTask;
        _cache.Remove(Selected.Device);
        return ScanAsync(Selected);
    }

    public string ShortTitlesText => ShowShortTitles ? "Hide short titles" : $"Show {HiddenCount} short title{(HiddenCount == 1 ? "" : "s")}";

    [RelayCommand]
    private void ToggleShortTitles() => ShowShortTitles = !ShowShortTitles;

    partial void OnShowShortTitlesChanged(bool value)
    {
        RebuildVisible();
        OnPropertyChanged(nameof(ShortTitlesText));
    }

    private void Apply(IReadOnlyList<OpticalDrive> drives)
    {
        // Update cards in place so selection and scroll position survive a rescan.
        foreach (var gone in Drives.Where(c => drives.All(d => d.Device != c.Device)).ToList())
        {
            Drives.Remove(gone);
            _cache.Remove(gone.Device);
            CancelScan(gone.Device);
            if (gone == Selected) { Selected = null; SetDisc(null); }
        }

        _looks++;
        foreach (var drive in drives)
        {
            var card = Drives.FirstOrDefault(c => c.Device == drive.Device);
            if (card is null)
            {
                card = new DriveCardViewModel(drive) { InsertedAt = _looks };
                Drives.Add(card);
            }
            else if (card.Drive != drive)
            {
                var mediaChanged = card.Drive.Media != drive.Media;
                card.Drive = drive;
                if (mediaChanged)
                {
                    card.InsertedAt = _looks;
                    CancelScan(drive.Device);
                    _cache.Remove(drive.Device);
                    card.Disc = null;
                    card.ScanError = null;
                }
                if (mediaChanged && card == Selected) LoadDiscFor(card);
            }

            // Scan a newly inserted video disc once, in the background. Each drive scans on its own,
            // so discs in several drives are read at the same time. A drive that is ripping is left alone.
            if (drive.Media.IsVideoDisc && !_cache.ContainsKey(drive.Device) && card.Disc is null && card.ScanError is null
                && !_scans.ContainsKey(drive.Device) && !_services.RipQueue.IsDriveBusy(drive.Device))
                _ = ScanAsync(card);
        }

        if (Selected is null && Drives.Count > 0)
            Select(Drives.FirstOrDefault(d => d.Drive.Media.IsVideoDisc) ?? Drives[0]);

        OnPropertyChanged(nameof(DrivesSummary));
        OnPropertyChanged(nameof(SelectedIsVideo));
        OnPropertyChanged(nameof(SelectedIsOther));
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
        ScanError = card.ScanError;
        ScanDetails = card.ScanDetails;
        IsScanning = _scans.ContainsKey(card.Device);
        if (card.Drive.Media.IsVideoDisc && !IsScanning && card.ScanError is null && !_services.RipQueue.IsDriveBusy(card.Device))
            _ = ScanAsync(card);
    }

    private void CancelScan(string device)
    {
        if (_scans.Remove(device, out var cts)) cts.Cancel();
    }

    /// <summary>
    /// Scans the card's disc. Each drive has at most one makemkvcon scan at a time: a new scan of a drive
    /// waits until the previous makemkvcon for it has exited, because a second process opening the same
    /// drive fails with "Failed to open disc". Different drives scan in parallel.
    /// </summary>
    private Task ScanAsync(DriveCardViewModel card)
    {
        CancelScan(card.Device);
        var cts = _scans[card.Device] = new CancellationTokenSource();
        var previous = _lastScan.GetValueOrDefault(card.Device) ?? Task.CompletedTask;
        var task = RunScanAsync(card, previous, cts);
        _lastScan[card.Device] = task;
        return task;
    }

    private async Task RunScanAsync(DriveCardViewModel card, Task previous, CancellationTokenSource cts)
    {
        var media = card.Drive.Media;
        card.IsScanning = true;
        card.ScanError = null;
        card.ScanDetails = null;
        if (card == Selected) { IsScanning = true; ScanError = null; ScanDetails = null; }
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
            DiscScanned?.Invoke(card, disc);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            card.ScanError = DescribeScanFailure(card.Drive, ex);
            card.ScanDetails = ex is RipFailedException { Details.Count: > 0 } rf
                ? "makemkvcon said:\n" + string.Join('\n', rf.Details.TakeLast(12))
                : null;
            if (card == Selected) { ScanError = card.ScanError; ScanDetails = card.ScanDetails; }
        }
        finally
        {
            if (_scans.TryGetValue(card.Device, out var current) && current == cts)
            {
                _scans.Remove(card.Device);
                card.IsScanning = false;
                if (card == Selected) IsScanning = false;
                if (card.Disc is null) ScanEnded?.Invoke(card);
            }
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
        OnPropertyChanged(nameof(DiscSummary));
        OnPropertyChanged(nameof(ShortTitlesText));
    }

    private void RebuildVisible()
    {
        VisibleTitles.Clear();
        foreach (var t in AllTitles.Where(t => ShowShortTitles || !t.IsShort)) VisibleTitles.Add(t);
        TitlesChanged?.Invoke();
    }
}
