using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewind.App.Services;
using Rewind.Core.Discs;
using Rewind.Core.Drives;
using Rewind.Core.Ripping;
using Rewind.Core.Storage;

namespace Rewind.App.ViewModels;

/// <summary>
/// Batch mode: every video disc inserted into any drive is scanned, planned and queued with no questions,
/// each drive rips its own disc in parallel, and the tray opens when the drive is done so the next disc can
/// go in. Also keeps each drive card's queue status current for the Drives screen.
/// </summary>
public sealed partial class BatchViewModel : ViewModelBase
{
    private readonly AppServices _services;

    /// <summary>The disc each drive was last queued for, so one disc is ripped once; cleared when the tray empties.</summary>
    private readonly Dictionary<string, DiscMedia> _handled = new(StringComparer.Ordinal);

    private readonly HashSet<RipJob> _counted = new();

    public BatchViewModel(AppServices services, DiscSession session)
    {
        _services = services;
        Session = session;
        var s = services.Settings;
        _isOn = s.BatchRipOnInsert;
        _withExtras = s.BatchTitles == BatchTitles.MainFeatureAndExtras;
        _ejectWhenDone = s.EjectWhenDone;

        session.DiscScanned += OnDiscScanned;
        services.DriveMonitor.DrivesChanged += drives => Dispatcher.UIThread.Post(() => OnDrivesChanged(drives));
        services.RipQueue.JobChanged += job => Dispatcher.UIThread.Post(() => OnJobChanged(job));
        services.RipQueue.DiscFinished += job => Dispatcher.UIThread.Post(() => _ = OnDiscFinishedAsync(job));
    }

    public DiscSession Session { get; }

    /// <summary>What happened, newest first.</summary>
    public ObservableCollection<string> Log { get; } = new();

    [ObservableProperty] public partial int Saved { get; set; }
    [ObservableProperty] public partial int Failed { get; set; }
    [ObservableProperty] public partial int Skipped { get; set; }

    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (!SetProperty(ref _isOn, value)) return;
            _services.Settings.BatchRipOnInsert = value;
            Save();
            AddLog(value ? "Batch mode on: discs are ripped as soon as they are inserted." : "Batch mode off.");
            if (value) QueueWaitingDiscs();
        }
    }

    private bool _isOn;

    public bool WithExtras
    {
        get => _withExtras;
        set
        {
            if (!SetProperty(ref _withExtras, value)) return;
            _services.Settings.BatchTitles = value ? BatchTitles.MainFeatureAndExtras : BatchTitles.MainFeature;
            Save();
        }
    }

    private bool _withExtras;

    public bool EjectWhenDone
    {
        get => _ejectWhenDone;
        set
        {
            if (!SetProperty(ref _ejectWhenDone, value)) return;
            _services.Settings.EjectWhenDone = value;
            Save();
        }
    }

    private bool _ejectWhenDone;

    public string Destination => _services.Settings.MoviesRoot;

    public string ParallelText
    {
        get
        {
            var s = _services.Settings;
            var limit = s.MaxParallelRips > 0 ? $"at most {s.MaxParallelRips} at once" : "one disc per drive, all drives at once";
            var scratch = string.IsNullOrWhiteSpace(s.ScratchFolder)
                ? "Files are written straight to the library."
                : $"Files go to {s.ScratchFolder} first, then copy to the library while the next disc rips.";
            return $"Ripping {limit}. {scratch} Change these in Settings.";
        }
    }

    /// <summary>Settings may have changed; refresh the text that shows them.</summary>
    public void RefreshSettings()
    {
        OnPropertyChanged(nameof(Destination));
        OnPropertyChanged(nameof(ParallelText));
    }

    [RelayCommand]
    private void ClearLog()
    {
        Log.Clear();
        Saved = Failed = Skipped = 0;
        _services.RipQueue.ClearFinished();
    }

    private void Save()
    {
        try { _services.SaveSettings(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AddLog($"Could not save settings: {ex.Message}"); }
    }

    /// <summary>When batch mode is switched on, discs that are already in drives and scanned are queued too.</summary>
    private void QueueWaitingDiscs()
    {
        foreach (var card in Session.Drives)
            if (card.Disc is { } disc) OnDiscScanned(card, disc);
    }

    private void OnDrivesChanged(IReadOnlyList<OpticalDrive> drives)
    {
        foreach (var d in drives.Where(d => !d.Media.IsVideoDisc))
        {
            _handled.Remove(d.Device);
            var card = Session.Drives.FirstOrDefault(c => c.Device == d.Device);
            if (card is { QueueStatus: not null } && !_services.RipQueue.IsDriveBusy(d.Device) && IsOn)
                card.QueueStatus = d.Media.Kind == MediaKind.None ? "Ready for the next disc" : null;
        }
    }

    private void OnDiscScanned(DriveCardViewModel card, DiscInfo disc)
    {
        if (!IsOn) return;
        var media = card.Drive.Media;
        if (_handled.TryGetValue(card.Device, out var done) && done == media) return;
        if (_services.RipQueue.Jobs.Any(j => j.Device == card.Device && j.IsActive)) return;
        _handled[card.Device] = media;

        var s = _services.Settings;
        var job = BatchPlanner.Plan(card.Device, disc, s.MoviesRoot, s.BatchTitles, TimeSpan.FromMinutes(s.MinTitleMinutes),
            s.RipOutput, s.EffectiveMoviesLosslessRoot);
        if (job is null)
        {
            Skip(card, disc.DisplayName, "no titles found");
            return;
        }

        var problems = _services.RipQueue.Check(job);
        if (problems.Count > 0)
        {
            var already = job.Titles.SelectMany(t => t.AllTargets).All(File.Exists);
            Skip(card, disc.DisplayName, already ? "already in the library" : string.Join(" ", problems));
            return;
        }

        _services.RipQueue.Enqueue(job);
        AddLog($"{card.Device}: queued {disc.DisplayName} ({FreeSpace.Format(job.RequiredBytes)}).");
    }

    private void Skip(DriveCardViewModel card, string disc, string why)
    {
        Skipped++;
        AddLog($"{card.Device}: skipped {disc}: {why}.");
        card.QueueStatus = $"Skipped: {why}";
        if (EjectWhenDone) _ = EjectAsync(card.Device);
    }

    private void OnJobChanged(RipJob job)
    {
        if (job.State is RipJobState.Done or RipJobState.Failed && _counted.Add(job))
        {
            if (job.State == RipJobState.Done)
            {
                Saved++;
                AddLog($"Saved {job.DiscName}: {string.Join(", ", job.SavedFiles.Select(Path.GetFileName))}.");
            }
            else
            {
                Failed++;
                AddLog($"{job.Device}: {job.DiscName} failed: {job.Error}");
            }
        }

        var card = Session.Drives.FirstOrDefault(c => c.Device == job.Device);
        if (card is null) return;
        switch (job.State)
        {
            case RipJobState.Queued when !_services.RipQueue.IsDriveBusy(job.Device):
                card.QueueStatus = $"Waiting to rip {job.DiscName}";
                card.QueuePercent = 0;
                break;
            case RipJobState.Ripping:
                card.QueueStatus = $"Ripping {job.DiscName} · {job.Fraction * 100:0}%"
                                   + (job.Remaining is { } r ? $" · {r:h\\:mm\\:ss} left" : string.Empty);
                card.QueuePercent = job.Fraction * 100;
                break;
        }
    }

    private async Task OnDiscFinishedAsync(RipJob job)
    {
        var card = Session.Drives.FirstOrDefault(c => c.Device == job.Device);
        var ok = job.State is RipJobState.Writing or RipJobState.Done;
        if (job.State == RipJobState.Cancelled)
        {
            if (card is not null) card.QueueStatus = "Cancelled";
            return;
        }

        if (ok) AddLog($"{job.Device}: finished reading {job.DiscName}.");

        if (card is not null)
        {
            card.QueuePercent = 0;
            card.QueueStatus = ok
                ? (EjectWhenDone ? "Done: insert the next disc" : "Done")
                : $"Failed: {job.Error}";
        }
        if (EjectWhenDone) await EjectAsync(job.Device);
    }

    private async Task EjectAsync(string device)
    {
        // Wait until no makemkvcon is using the drive, then open the tray.
        if (_services.RipQueue.IsDriveBusy(device)) return;
        var problem = await DiscEjector.EjectAsync(_services.Runner, device);
        if (problem is not null) AddLog(problem);
        _services.DriveMonitor.RescanNow();
    }

    private void AddLog(string line)
    {
        Log.Insert(0, $"{DateTime.Now:HH:mm} {line}");
        while (Log.Count > 200) Log.RemoveAt(Log.Count - 1);
    }
}
