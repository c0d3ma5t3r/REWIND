using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewind.App.Services;
using Rewind.Core.Discs;
using Rewind.Core.Drives;
using Rewind.Core.Metadata;
using Rewind.Core.Naming;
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
        _isTv = s.BatchTv;
        SeriesTitle = s.BatchSeriesTitle;
        SeriesYear = s.BatchSeriesYear?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        SeriesImdbId = s.BatchSeriesImdbId;
        Season = s.BatchSeason.ToString(CultureInfo.InvariantCulture);
        NextEpisode = s.BatchNextEpisode.ToString(CultureInfo.InvariantCulture);
        _loaded = true;
        UpdateShowNote();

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

    public string Destination => IsTv ? _services.Settings.ShowsRoot : _services.Settings.MoviesRoot;

    /// <summary>Movies (each disc named from its label) or TV discs of one show, numbered on from disc to disc.</summary>
    public bool IsTv
    {
        get => _isTv;
        set
        {
            if (!SetProperty(ref _isTv, value)) return;
            OnPropertyChanged(nameof(IsMovie));
            OnPropertyChanged(nameof(Destination));
            _services.Settings.BatchTv = value;
            Save();
        }
    }

    public bool IsMovie
    {
        get => !IsTv;
        set => IsTv = !value;
    }

    private bool _isTv;
    private readonly bool _loaded;

    /// <summary>TVmaze's episodes for the show, looked up on request or before the first disc.</summary>
    private EpisodeGuide? _guide;
    private string? _guideKey;

    /// <summary>TV discs are planned one at a time, so two drives finishing a scan together never share numbers.</summary>
    private readonly SemaphoreSlim _tvPlanning = new(1, 1);

    [ObservableProperty] public partial string SeriesTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string SeriesYear { get; set; } = string.Empty;
    [ObservableProperty] public partial string SeriesImdbId { get; set; } = string.Empty;
    [ObservableProperty] public partial string Season { get; set; } = "1";
    [ObservableProperty] public partial string NextEpisode { get; set; } = "1";
    [ObservableProperty] public partial string? ShowNote { get; set; }
    [ObservableProperty] public partial bool IsLookingUp { get; set; }

    partial void OnSeriesTitleChanged(string value) => ShowEdited();
    partial void OnSeriesYearChanged(string value) => ShowEdited();
    partial void OnSeriesImdbIdChanged(string value) => ShowEdited();
    partial void OnSeasonChanged(string value) => ShowEdited();
    partial void OnNextEpisodeChanged(string value) => ShowEdited();

    private void ShowEdited()
    {
        if (!_loaded) return;
        var s = _services.Settings;
        s.BatchSeriesTitle = SeriesTitle.Trim();
        s.BatchSeriesYear = ParseInt(SeriesYear);
        s.BatchSeriesImdbId = SeriesImdbId.Trim();
        s.BatchSeason = Math.Max(0, ParseInt(Season) ?? 1);
        s.BatchNextEpisode = Math.Max(1, ParseInt(NextEpisode) ?? 1);
        Save();
        UpdateShowNote();
    }

    [RelayCommand]
    private async Task LookUpShow()
    {
        _guideKey = null;
        await EnsureGuideAsync();
    }

    /// <summary>Looks the show up on TVmaze once per name and IMDb id; without it, episodes are numbered in order.</summary>
    private async Task EnsureGuideAsync()
    {
        var key = $"{SeriesTitle.Trim()}|{SeriesImdbId.Trim()}";
        if (_guideKey == key || string.IsNullOrWhiteSpace(SeriesTitle) && string.IsNullOrWhiteSpace(SeriesImdbId)) return;
        IsLookingUp = true;
        try
        {
            var tvmaze = new TvMazeClient(_services.Http);
            var show = await tvmaze.FindShowAsync(SeriesTitle, ImdbIdOrNull(SeriesImdbId));
            _guideKey = key;
            if (show is null)
            {
                _guide = null;
                ShowNote = $"TVmaze has no show named \"{SeriesTitle.Trim()}\": episodes will be numbered in order, without titles.";
                return;
            }
            _guide = new EpisodeGuide(await tvmaze.EpisodesAsync(show.Id));
            if (string.IsNullOrWhiteSpace(SeriesTitle)) SeriesTitle = show.Name;
            if (string.IsNullOrWhiteSpace(SeriesYear) && show.Year is { } y) SeriesYear = y.ToString(CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(SeriesImdbId) && show.ImdbId is { } imdb) SeriesImdbId = imdb;
            UpdateShowNote(show.Name, show.Year);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            _guide = null;
            ShowNote = $"Could not reach TVmaze ({ex.Message}): episodes will be numbered in order, without titles.";
        }
        finally
        {
            IsLookingUp = false;
        }
    }

    private void UpdateShowNote(string? foundName = null, int? foundYear = null)
    {
        var season = Math.Max(0, ParseInt(Season) ?? 1);
        var episode = Math.Max(1, ParseInt(NextEpisode) ?? 1);
        var code = string.Create(CultureInfo.InvariantCulture, $"S{season:00}E{episode:00}");
        var known = _guide?.Slots.FirstOrDefault(x => x.Season == season && x.Episode == episode);
        var next = known?.Title is { } t ? $"{code} {t}" : code;
        var found = foundName is null ? "" : $"Found {foundName}{(foundYear is { } y ? $" ({y})" : "")} on TVmaze. ";
        ShowNote = $"{found}The next disc starts at {next}; each disc carries on from the one before.";
    }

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

        if (IsTv)
        {
            _ = QueueTvDiscAsync(card, disc);
            return;
        }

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

    /// <summary>
    /// Plans a TV disc from where the last one ended, queues it, and moves the next episode on. Discs are
    /// numbered in the order their scans finish, so insert them in order.
    /// </summary>
    private async Task QueueTvDiscAsync(DriveCardViewModel card, DiscInfo disc)
    {
        await _tvPlanning.WaitAsync();
        try
        {
            if (string.IsNullOrWhiteSpace(SeriesTitle))
            {
                Skip(card, disc.DisplayName, "type the show's name on the Batch screen first");
                return;
            }
            await EnsureGuideAsync();

            var s = _services.Settings;
            var show = new BatchShow(new SeriesName(SeriesTitle.Trim(), ParseInt(SeriesYear), ImdbIdOrNull(SeriesImdbId)),
                Math.Max(0, ParseInt(Season) ?? 1), Math.Max(1, ParseInt(NextEpisode) ?? 1), _guide, s.EpisodeStyle);
            var plan = BatchPlanner.PlanTv(card.Device, disc, s.ShowsRoot, show, s.RipOutput, s.EffectiveShowsLosslessRoot);
            if (plan is null)
            {
                Skip(card, disc.DisplayName, "no episodes found");
                return;
            }

            var problems = _services.RipQueue.Check(plan.Job);
            if (problems.Count > 0)
            {
                Skip(card, disc.DisplayName, string.Join(" ", problems));
                return;
            }

            _services.RipQueue.Enqueue(plan.Job);
            AddLog($"{card.Device}: queued {disc.DisplayName} as {plan.Range} ({FreeSpace.Format(plan.Job.RequiredBytes)}).");
            foreach (var m in plan.Mismatches)
                AddLog($"{card.Device}: check {m.Slot.Code}: the title is {m.Length:h\\:mm\\:ss}, TVmaze lists {m.Slot.Runtime?.TotalMinutes:0} min.");
            Season = plan.NextSeason.ToString(CultureInfo.InvariantCulture);
            NextEpisode = plan.NextEpisode.ToString(CultureInfo.InvariantCulture);
        }
        finally
        {
            _tvPlanning.Release();
        }
    }

    private static int? ParseInt(string? s) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static string? ImdbIdOrNull(string? s) =>
        s?.Trim() is { Length: > 0 } id && System.Text.RegularExpressions.Regex.IsMatch(id, @"^tt\d{5,10}$") ? id : null;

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
