using Rewind.Core.Desktop;
using Rewind.Core.Transcode;
using System.Collections.Concurrent;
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
using Rewind.Core.Subtitles;

namespace Rewind.App.ViewModels;

/// <summary>
/// Auto-rip, on the Rip screen: every video disc inserted into any drive is read straight away
/// (each drive its own disc, in parallel) and ejected, as movies or as one TV show numbered on from disc
/// to disc. Reading doesn't depend on the names, so each disc's files then wait on the review list with
/// suggested names until they are saved (or, with "Save clear matches automatically", only when
/// something looks off). Also keeps each drive card's queue status current for the Drives screen.
/// </summary>
public sealed partial class AutoRipViewModel : ViewModelBase
{
    private readonly AppServices _services;
    private readonly RipHistory _history = RipHistory.Default();
    private readonly SessionProgress _progress = SessionProgress.Default();

    /// <summary>The disc each drive was last queued for, so one disc is ripped once; cleared when the tray empties.</summary>
    private readonly Dictionary<string, DiscMedia> _handled = new(StringComparer.Ordinal);

    /// <summary>Scanned discs waiting for their turn to be planned (see <see cref="PlanWaitingAsync"/>), by drive.</summary>
    private readonly Dictionary<string, DiscInfo> _waiting = new(StringComparer.Ordinal);
    private bool _planningLine;

    /// <summary>The next episode (or the show) was typed since the last disc, so the next disc starts there.</summary>
    private bool _nextTyped;

    private readonly HashSet<RipJob> _counted = new();

    /// <summary>The disc each job reads, so a finished read goes into the history of ripped discs.</summary>
    private readonly ConcurrentDictionary<RipJob, DiscInfo> _discs = new();

    /// <summary>The names of discs saved without review, by rip, to remember once they are saved.</summary>
    private readonly ConcurrentDictionary<string, ReviewNotes> _planned = new(StringComparer.Ordinal);

    /// <summary>Discs are planned one at a time, so two drives finishing a scan together never share episode numbers.</summary>
    private readonly SemaphoreSlim _planning = new(1, 1);

    private readonly bool _loaded;

    public AutoRipViewModel(AppServices services, DiscSession session)
    {
        _services = services;
        Session = session;
        var s = services.Settings;
        _isOn = s.BatchRipOnInsert;
        _withExtras = s.BatchTitles == BatchTitles.MainFeatureAndExtras;
        _ejectWhenDone = s.EjectWhenDone;
        _saveClearMatches = s.AutoSaveClearMatches;
        _isTv = s.BatchTv;
        SeriesTitle = s.BatchSeriesTitle;
        SeriesYear = s.BatchSeriesYear?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        SeriesImdbId = s.BatchSeriesImdbId;
        Season = s.BatchSeason.ToString(CultureInfo.InvariantCulture);
        NextEpisode = s.BatchNextEpisode.ToString(CultureInfo.InvariantCulture);
        _loaded = true;
        UpdateShowNote();

        session.DiscScanned += OnDiscScanned;
        session.ScanEnded += card => { _ = PlanWaitingAsync(); };
        services.DriveMonitor.DrivesChanged += drives => Dispatcher.UIThread.Post(() => OnDrivesChanged(drives));
        services.RipQueue.JobChanged += job => Dispatcher.UIThread.Post(() => OnJobChanged(job));
        services.RipQueue.DiscFinished += job => Dispatcher.UIThread.Post(() => _ = OnDiscFinishedAsync(job));

        // Discs read but not yet saved when REWIND last closed.
        foreach (var job in services.RipQueue.RestoreHeld([s.MoviesRoot, s.ShowsRoot]))
            OnJobChanged(job);
        // Discs read whose files were still being encoded or copied: carry on where they stopped.
        foreach (var job in services.RipQueue.ResumeInterrupted([s.MoviesRoot, s.ShowsRoot]))
            AddLog($"Carrying on with {job.DiscName} after an interruption ({job.Placed.Count} file(s) were already saved).");
    }

    public DiscSession Session { get; }

    /// <summary>Each disc of the session (a box set, say) and where it is up to. Kept across restarts.</summary>
    internal SessionProgress Discs => _progress;

    /// <summary>The folder a finished rip saved into, if it is still there.</summary>
    internal string? FolderOf(string jobId) =>
        _history.FilesOf(jobId).Select(Path.GetDirectoryName).FirstOrDefault(Directory.Exists);

    // The options in one line, shown while the panel is folded.
    public string ShowSummary => !IsTv ? "Movies"
        : string.IsNullOrWhiteSpace(SeriesTitle) ? "TV show"
        : ParseInt(SeriesYear) is { } year ? $"{SeriesTitle.Trim()} ({year})" : SeriesTitle.Trim();

    public string NextSummary => !IsTv ? "named from the disc label"
        : string.Create(CultureInfo.InvariantCulture, $"next disc starts at S{NextSeasonValue:00}E{NextEpisodeValue:00}");

    public string SavesSummary => _services.Settings.RipOutput switch
    {
        RipOutput.Smaller => "Smaller",
        RipOutput.Both => "Lossless and smaller",
        _ => "Lossless",
    };

    /// <summary>TV discs can't be read until the show has a name, so the options stay open for it.</summary>
    public bool NeedsShowName => IsTv && string.IsNullOrWhiteSpace(SeriesTitle);

    private void RefreshSummary()
    {
        OnPropertyChanged(nameof(ShowSummary));
        OnPropertyChanged(nameof(NextSummary));
        OnPropertyChanged(nameof(SavesSummary));
        OnPropertyChanged(nameof(NeedsShowName));
    }

    [RelayCommand]
    private void ClearProgress()
    {
        // Finished discs leave the list and the queue. Discs waiting for review or still in progress stay.
        var live = _services.RipQueue.Jobs.Where(j => j.IsActive || j.IsHeld || j.CanResume).Select(j => j.Id)
            .Concat(Inbox.Select(i => i.Job.Id)).ToHashSet(StringComparer.Ordinal);
        _progress.Clear(isLive: live.Contains);
        _services.RipQueue.ClearFinished();
    }

    /// <summary>What happened, newest first.</summary>
    public ObservableCollection<string> Log { get; } = new();

    /// <summary>Discs read and waiting for their names to be checked, oldest first.</summary>
    public ObservableCollection<ReviewItemViewModel> Inbox { get; } = new();

    public bool HasInbox => Inbox.Count > 0;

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
            AddLog(value ? "Auto-rip on: discs are read as soon as they are inserted." : "Auto-rip off.");
            if (value)
            {
                QueueWaitingDiscs();
                return;
            }
            foreach (var card in Session.Drives.Where(c => _waiting.ContainsKey(c.Device)))
            {
                _handled.Remove(card.Device);
                card.QueueStatus = null;
            }
            _waiting.Clear();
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

    // What each auto-ripped disc saves: the same setting as Settings › What a rip saves.
    public bool SavesLossless { get => IsOutput(RipOutput.Lossless); set => SetOutput(RipOutput.Lossless, value); }
    public bool SavesSmaller { get => IsOutput(RipOutput.Smaller); set => SetOutput(RipOutput.Smaller, value); }
    public bool SavesBoth { get => IsOutput(RipOutput.Both); set => SetOutput(RipOutput.Both, value); }

    private bool IsOutput(RipOutput output) => _services.Settings.RipOutput == output;

    private void SetOutput(RipOutput output, bool on)
    {
        if (on && _services.Settings.RipOutput != output)
        {
            _services.Settings.RipOutput = output;
            Save();
            SettingsChanged?.Invoke();
        }
        // A segment can't be switched off by clicking it again: one choice is always on.
        OnPropertyChanged(nameof(SavesLossless));
        OnPropertyChanged(nameof(SavesSmaller));
        OnPropertyChanged(nameof(SavesBoth));
        RefreshSummary();
    }

    /// <summary>Raised when this panel changes a setting that the Settings screen shows.</summary>
    public event Action? SettingsChanged;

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

    /// <summary>Save a disc without asking when nothing about it looks off.</summary>
    public bool SaveClearMatches
    {
        get => _saveClearMatches;
        set
        {
            if (!SetProperty(ref _saveClearMatches, value)) return;
            _services.Settings.AutoSaveClearMatches = value;
            Save();
        }
    }

    private bool _saveClearMatches;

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
            RefreshSummary();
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

    /// <summary>TVmaze's episodes for the show, looked up on request or before the first disc.</summary>
    private EpisodeGuide? _guide;
    private string? _guideKey;

    [ObservableProperty] public partial string SeriesTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string SeriesYear { get; set; } = string.Empty;
    [ObservableProperty] public partial string SeriesImdbId { get; set; } = string.Empty;
    [ObservableProperty] public partial string Season { get; set; } = "1";
    [ObservableProperty] public partial string NextEpisode { get; set; } = "1";
    [ObservableProperty] public partial string? ShowNote { get; set; }
    [ObservableProperty] public partial bool IsLookingUp { get; set; }

    partial void OnSeriesTitleChanged(string oldValue, string newValue)
    {
        // An IMDb id and year belong to one series: never carry them over to another.
        if (_loaded && !IsLookingUp && !string.IsNullOrWhiteSpace(oldValue)
            && !string.Equals(oldValue.Trim(), newValue.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            SeriesImdbId = string.Empty;
            SeriesYear = string.Empty;
        }
        if (_loaded && !IsLookingUp) _nextTyped = true;
        ShowEdited();
    }

    partial void OnSeriesYearChanged(string value) => ShowEdited();
    partial void OnSeriesImdbIdChanged(string value) => ShowEdited();
    partial void OnSeasonChanged(string value) => NextEdited();
    partial void OnNextEpisodeChanged(string value) => NextEdited();

    private void NextEdited()
    {
        if (_loaded) _nextTyped = true;
        ShowEdited();
    }

    /// <summary>Moves the next episode on, after a disc was numbered.</summary>
    /// <param name="lastDisc">The label of the last disc in order.</param>
    private void MoveNext(int season, int episode, string lastDisc)
    {
        _services.Settings.BatchLastDisc = lastDisc;
        Season = season.ToString(CultureInfo.InvariantCulture);
        NextEpisode = episode.ToString(CultureInfo.InvariantCulture);
        _nextTyped = false;
        Save();
    }

    private void ShowEdited()
    {
        if (!_loaded) return;
        RefreshSummary();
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
            _guideKey = $"{SeriesTitle.Trim()}|{SeriesImdbId.Trim()}";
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

    internal int NextSeasonValue => Math.Max(0, ParseInt(Season) ?? 1);

    internal int NextEpisodeValue => Math.Max(1, ParseInt(NextEpisode) ?? 1);

    /// <summary>The TVmaze guide for a series, if it is the auto-rip show's.</summary>
    internal EpisodeGuide? GuideFor(string series) =>
        string.Equals(series.Trim(), SeriesTitle.Trim(), StringComparison.OrdinalIgnoreCase) ? _guide : null;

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
                ? "Files wait in a hidden folder in the library."
                : $"Files wait in {s.ScratchFolder}, then copy to the library once saved.";
            return $"Reading {limit}. {scratch} Change these in Settings.";
        }
    }

    /// <summary>Settings may have changed; refresh the text that shows them.</summary>
    public void RefreshSettings()
    {
        OnPropertyChanged(nameof(SavesLossless));
        OnPropertyChanged(nameof(SavesSmaller));
        OnPropertyChanged(nameof(SavesBoth));
        OnPropertyChanged(nameof(Destination));
        OnPropertyChanged(nameof(ParallelText));
        RefreshSummary();
    }

    /// <summary>A rip started by hand on the Rip screen: noted so the same disc is recognised later.</summary>
    /// <param name="notes">Its names, when it is held for the subtitle check.</param>
    public void Track(RipJob job, DiscInfo disc, ReviewNotes? notes = null)
    {
        _discs[job] = disc;
        if (notes is null) _progress.Update(job);
        else ShowProgress(job, notes);
    }

    internal void ShowProgress(RipJob job, ReviewNotes notes)
    {
        var tv = notes.Kind == LibraryKind.TvShow;
        _progress.Update(job,
            tv && notes.Episodes.Count > 0
                ? EpisodeSlot.RangeOf(notes.Episodes)
                : notes.MovieTitle,
            tv ? notes.Episodes.Select((e, i) => new ProgressEpisode(e.Code, e.Title)
            {
                Confirmed = i < notes.SubtitleChecks.Count && notes.SubtitleChecks[i].StateFor(e) == EpisodeCheckState.Confirmed,
            }).ToList() : null);
    }

    /// <summary>Subtitles are checked one disc at a time: it reads whole files and uses the CPU.</summary>
    internal SemaphoreSlim CheckSlot { get; } = new(1, 1);

    /// <summary>Raised when a disc's subtitle check starts or ends.</summary>
    public event Action? ChecksChanged;

    internal void CheckingChanged(ReviewItemViewModel _) => ChecksChanged?.Invoke();

    private readonly Dictionary<string, (TvShow Show, EpisodeGuide Guide)> _guides = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>TVmaze's guide for a series, and the series with its year and IMDb id if it had none. No guide when TVmaze can't be reached.</summary>
    /// <param name="refresh">Asks TVmaze again even if the show was looked up before.</param>
    internal async Task<(SeriesName Series, EpisodeGuide? Guide)> GuideAsync(SeriesName series, CancellationToken cancellationToken, bool refresh = false)
    {
        var key = $"{series.Title}|{series.ImdbId}";
        if (refresh || !_guides.TryGetValue(key, out var known))
        {
            try
            {
                var tvmaze = new TvMazeClient(_services.Http);
                if (await tvmaze.FindShowAsync(series.Title, series.ImdbId, cancellationToken) is not { } show) return (series, null);
                known = _guides[key] = (show, new EpisodeGuide(await tvmaze.EpisodesAsync(show.Id, cancellationToken)));
            }
            catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                return (series, null);
            }
        }
        return (series with { Year = series.Year ?? known.Show.Year, ImdbId = series.ImdbId ?? known.Show.ImdbId }, known.Guide);
    }

    [RelayCommand]
    private void ClearLog()
    {
        Log.Clear();
        Saved = Failed = Skipped = 0;
    }

    /// <summary>Saves every disc on the list whose names check out; the others stay with their problem shown.</summary>
    [RelayCommand]
    private void SaveAll()
    {
        // A disc whose subtitles are being checked may turn out to be named wrong.
        foreach (var item in Inbox.Where(i => !i.IsChecking).ToList()) item.SaveCommand.Execute(null);
    }

    private void Save()
    {
        try { _services.SaveSettings(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AddLog($"Could not save settings: {ex.Message}"); }
    }

    /// <summary>When auto-rip is switched on, discs that are already in drives and scanned are queued too.</summary>
    private void QueueWaitingDiscs()
    {
        foreach (var card in Session.Drives)
            if (card.Disc is { } disc) OnDiscScanned(card, disc);
    }

    private void OnDrivesChanged(IReadOnlyList<OpticalDrive> drives)
    {
        // A disc taken out (or a drive unplugged) no longer holds up the discs after it.
        foreach (var gone in _waiting.Keys.Where(k => drives.FirstOrDefault(d => d.Device == k)?.Media.IsVideoDisc != true).ToList())
            _waiting.Remove(gone);
        foreach (var gone in _handled.Keys.Where(k => drives.All(d => d.Device != k)).ToList())
            _handled.Remove(gone);
        foreach (var d in drives.Where(d => !d.Media.IsVideoDisc))
        {
            _handled.Remove(d.Device);
            var card = Session.Drives.FirstOrDefault(c => c.Device == d.Device);
            if (card is not null) card.RipAgain = null;
            if (card is { QueueStatus: not null } && !_services.RipQueue.IsDriveBusy(d.Device) && IsOn)
                card.QueueStatus = d.Media.Kind == MediaKind.None ? "Ready for the next disc" : null;
        }
        _ = PlanWaitingAsync();
    }

    private void OnDiscScanned(DriveCardViewModel card, DiscInfo disc)
    {
        if (!IsOn) return;
        var media = card.Drive.Media;
        if (_handled.TryGetValue(card.Device, out var done) && done == media) return;
        // Only a disc still being read holds the drive: an earlier disc's encodes and copies run in the
        // background, so the next disc is read meanwhile.
        if (_services.RipQueue.Jobs.Any(j => j.Device == card.Device && j.State is RipJobState.Queued or RipJobState.Ripping)) return;
        _handled[card.Device] = media;
        _waiting[card.Device] = disc;
        _ = PlanWaitingAsync();
    }

    /// <summary>
    /// Plans the scanned discs in the order of <see cref="DiscOrder"/>. A TV disc waits while a disc that
    /// comes before it is still being scanned in another drive, since how many episodes that one holds says
    /// where this one starts. Movies don't depend on each other.
    /// </summary>
    private async Task PlanWaitingAsync()
    {
        if (_planningLine) return;
        _planningLine = true;
        try
        {
            while (NextInLine() is { } next)
            {
                _waiting.Remove(next.Card.Device);
                await QueueDiscAsync(next.Card, next.Disc);
            }
        }
        finally
        {
            _planningLine = false;
        }
    }

    private (DriveCardViewModel Card, DiscInfo Disc)? NextInLine()
    {
        // Another disc was put in the drive meanwhile: the scan it waited with is not this disc's.
        foreach (var stale in Session.Drives.Where(c => _waiting.TryGetValue(c.Device, out var d) && c.Disc != d).ToList())
            _waiting.Remove(stale.Device);

        var line = DiscOrder.Sort(Session.Drives.Where(c => c.Drive.Media.IsVideoDisc && (_waiting.ContainsKey(c.Device) || (c.IsScanning && !IsHandled(c)))),
            LabelOf, c => c.InsertedAt);
        var first = IsTv ? line.FirstOrDefault() : line.FirstOrDefault(c => _waiting.ContainsKey(c.Device));
        if (first is null) return null;
        if (_waiting.TryGetValue(first.Device, out var disc)) return (first, disc);
        foreach (var card in line.Where(c => _waiting.ContainsKey(c.Device)))
            card.QueueStatus = $"Waiting for {LabelOf(first)} in {first.Device}, to number the episodes in order";
        return null;
    }

    private bool IsHandled(DriveCardViewModel card) => _handled.TryGetValue(card.Device, out var media) && media == card.Drive.Media;

    /// <summary>The disc's label as udev reads it, which is known before the disc is scanned.</summary>
    private static string LabelOf(DriveCardViewModel card) => card.Drive.Media.Label ?? card.Disc?.DisplayName ?? card.MediaText;

    /// <summary>A disc on the list, with its rip and review entry while it has them.</summary>
    private sealed record ListedDisc(DiscProgress Progress, RipJob? Job, ReviewItemViewModel? Item)
    {
        public string Label => Progress.Disc;

        /// <summary>Being read, to wait for review afterwards: its names can still change.</summary>
        public bool IsHeldLater => Item is null && Job is { HoldForReview: true, State: RipJobState.Queued or RipJobState.Ripping or RipJobState.AwaitingReview };

        public ReviewNotes? Notes => IsHeldLater ? ReviewNotes.FromJson(Job!.ReviewData) : null;

        public IReadOnlyList<EpisodeSlot> Regular =>
            (Item is { IsTv: true } ? Item.Episodes.Select(r => r.ToSlot()) : (Progress.Episodes ?? []).Select(e => DiscOrder.ParseCode(e.Code)))
            .OfType<EpisodeSlot>().Where(e => !e.IsSpecial).ToList();

        public NumberedDisc Numbered => new(Label, EpisodeSlot.Ends(Regular).First, EpisodeSlot.Ends(Regular).Last,
            Item?.InOrderDoubt ?? Notes?.Flags.Any(DiscOrder.IsDoubt) ?? false);
    }

    /// <summary>Every disc on the list, in the order they were numbered.</summary>
    private List<ListedDisc> ListedDiscs()
    {
        var jobs = _services.RipQueue.Jobs.ToDictionary(j => j.Id, StringComparer.Ordinal);
        return _progress.All.Select(d => new ListedDisc(d, jobs.GetValueOrDefault(d.JobId), Inbox.FirstOrDefault(i => i.Job.Id == d.JobId))).ToList();
    }

    /// <summary>
    /// The discs after one of a box set, by disc number, each only once (the newest rip of it).
    /// </summary>
    private List<ListedDisc> DiscsAfter(string label, int number) => ListedDiscs()
        .Select(d => (Disc: d, Number: DiscOrder.InSetOf(label, d.Label)))
        .Where(d => d.Number > number).GroupBy(d => d.Number).OrderBy(g => g.Key).Select(g => g.Last().Disc).ToList();

    /// <summary>
    /// Numbers discs that wait for review, or will once they are read, on from a start. Discs already saved
    /// (or being saved) keep their names, and the ones after them carry on from those.
    /// </summary>
    /// <param name="settled">Whether the start is certain, so the discs' doubts about their order go.</param>
    /// <param name="all">Also discs whose names were typed or confirmed by subtitles.</param>
    private (int Season, int Episode, int Count) RenumberOn(IEnumerable<ListedDisc> discs, int season, int episode, bool settled, bool all)
    {
        var count = 0;
        foreach (var disc in discs)
        {
            var last = EpisodeSlot.Ends(disc.Regular).Last;
            if (disc.Item is { IsTv: true } item && (all || !item.IsSettled))
            {
                item.Renumber(season, episode, GuideFor(item.SeriesTitle), settled);
                last = item.LastRegularEpisode();
                count++;
            }
            else if (disc.IsHeldLater && disc.Notes is { Kind: LibraryKind.TvShow } notes)
            {
                var job = disc.Job!;
                notes = AutoRipPlanner.Renumber(notes, notes.EpisodeLengths(job.Titles.Select(t => t.Title).ToList()), season, episode, GuideFor(notes.SeriesTitle),
                    TakenSpecials(notes.SeriesTitle, job).Concat(SavedSpecials(new SeriesName(notes.SeriesTitle, notes.SeriesYear, notes.SeriesImdbId))).ToList(), settled);
                job.ReviewData = notes.ToJson();
                RipQueue.SaveReviewData(job);
                ShowProgress(job, notes);
                last = EpisodeSlot.Ends(notes.Episodes).Last;
                count++;
            }
            if (last is not null) (season, episode) = After(last);
        }
        return (season, episode, count);
    }

    private (int Season, int Episode) After(EpisodeSlot last) => _guide?.NextAfter(last) ?? (last.Season, last.End + 1);

    /// <summary>
    /// The episodes of a box set's other discs whose names no longer change by themselves, so a disc numbered
    /// over them is held. Not those of failed rips, or of saved ones whose files are gone.
    /// </summary>
    private Dictionary<string, string> UsedEpisodes(string label)
    {
        var used = new Dictionary<string, string>(StringComparer.Ordinal);
        if (SessionProgress.DiscNumberOf(label) is not { } number) return used;
        foreach (var disc in ListedDiscs().Where(d => DiscOrder.InSetOf(label, d.Label) is { } n && n != number))
        {
            if (disc.IsHeldLater || disc.Item is { IsSettled: false }) continue;
            if (disc.Progress.State is DiscProgressState.Failed or DiscProgressState.Cancelled) continue;
            if (disc.Progress.State == DiscProgressState.Saved && !_history.FilesOf(disc.Progress.JobId).Any(File.Exists)) continue;
            foreach (var e in disc.Regular.SelectMany(e => e.Parts())) used[e.Code] = disc.Label;
        }
        return used;
    }

    /// <summary>Discs found in the drives at the same moment, whose labels don't tell which comes first.</summary>
    private string? LoadedTogether(DriveCardViewModel card) =>
        Session.Drives.FirstOrDefault(c => c != card && c.InsertedAt == card.InsertedAt && c.Drive.Media.IsVideoDisc && !DiscOrder.SameSet(LabelOf(c), LabelOf(card))) is { } other
            ? $"{DiscOrder.DoubtPrefix}{LabelOf(other)} in {other.Device} was put in at the same time, and the labels don't say which comes first."
            : null;

    /// <summary>
    /// Plans a disc (a TV disc from where the one before it ended), queues it, and moves the next episode on.
    /// </summary>
    private async Task QueueDiscAsync(DriveCardViewModel card, DiscInfo disc, bool force = false)
    {
        await _planning.WaitAsync();
        try
        {
            if (!force)
            {
                var check = _history.Check(disc, id => Inbox.Any(i => i.Job.Id == id));
                var when = check.Entry?.At.LocalDateTime.ToString("MMM d, HH:mm", CultureInfo.CurrentCulture);
                switch (check.Status)
                {
                    case RipHistoryStatus.StillSaved:
                        Skip(card, disc, $"already ripped on {when}, and its files are still there");
                        return;
                    case RipHistoryStatus.WaitingForReview:
                        Skip(card, disc, "already read; it is waiting on the review list", offerRipAgain: false);
                        return;
                    case RipHistoryStatus.LibraryUnreachable:
                        Skip(card, disc, $"ripped on {when}, but its library folder can't be reached to check its files (is the NAS mounted?)");
                        return;
                    case RipHistoryStatus.Rip when check.Missing > 0:
                        AddLog($"{card.Device}: {disc.DisplayName} was ripped on {when}, but {check.Missing} of its files are gone; ripping it again.");
                        break;
                }
            }

            var s = _services.Settings;
            BatchShow? show = null;
            DiscStart? start = null;
            var label = disc.DisplayName;
            var fingerprint = RipHistory.Fingerprint(disc);
            var failedBefore = _discs.Where(d => d.Key.State is RipJobState.Failed or RipJobState.Cancelled && RipHistory.Fingerprint(d.Value) == fingerprint)
                .Select(d => d.Key).ToList();
            if (IsTv)
            {
                if (string.IsNullOrWhiteSpace(SeriesTitle))
                {
                    Skip(card, disc.DisplayName, "type the show's name first");
                    return;
                }
                await EnsureGuideAsync();
                // Discs saved before (also in earlier sessions, or since cleared from the list), then the list's.
                var saved = _history.SavedDiscs().Where(d => AutoRipPlanner.SameName(d.Numbers.Series, SeriesTitle))
                    .Select(d => new NumberedDisc(d.Label, EpisodeSlot.Ends(d.Numbers.Episodes).First, EpisodeSlot.Ends(d.Numbers.Episodes).Last));
                var guess = EpisodeDetector.Detect(disc.Titles);
                var onDisc = guess.Layout == EpisodeLayout.OneTitle ? guess.SuggestedSplit : guess.Episodes.Count + guess.Doubles.Count;
                start = DiscOrder.StartFor(label, (NextSeasonValue, NextEpisodeValue), _nextTyped,
                    saved.Concat(ListedDiscs().Select(d => d.Numbered)), s.BatchLastDisc, _guide, onDisc);
                // Without a disc number, the same disc after a failed read is told by its titles.
                if (!_nextTyped && SessionProgress.DiscNumberOf(label) is null
                    && ListedDiscs().LastOrDefault(d => d.Job is { } j && failedBefore.Contains(j)) is { } failed && EpisodeSlot.Ends(failed.Regular).First is { } first)
                    start = new DiscStart(first.Season, first.Episode, IsLate: true);
                show = new BatchShow(new SeriesName(SeriesTitle.Trim(), ParseInt(SeriesYear), ImdbIdOrNull(SeriesImdbId)),
                    start.Season, start.Episode, _guide, s.EpisodeStyle,
                    TakenSpecials(SeriesTitle));
            }

            var settings = new AutoRipSettings(IsTv ? LibraryKind.TvShow : LibraryKind.Movie, s.MoviesRoot, s.ShowsRoot,
                s.BatchTitles, TimeSpan.FromMinutes(s.MinTitleMinutes), show, s.RipOutput,
                s.EffectiveMoviesLosslessRoot, s.EffectiveShowsLosslessRoot)
            {
                OrderDoubt = start?.Doubt ?? LoadedTogether(card),
                UsedEpisodes = UsedEpisodes(label),
                Remembered = IsTv && !_nextTyped ? _history.NumbersFor(disc) : null,
            };
            var plan = AutoRipPlanner.Plan(card.Device, disc, settings, s.EpisodeStyle, SaveClearMatches, _services.ChecksEpisodes);
            if (plan.Job is not { } job || plan.Notes is not { } notes)
            {
                Skip(card, disc.DisplayName, plan.SkipReason ?? "nothing to rip");
                return;
            }

            // Read again after it failed half way: the episodes saved then stay as they are.
            job.KeepSaved(failedBefore.SelectMany(j => j.SavedFiles));
            var problems = _services.RipQueue.Check(job);
            if (problems.Count > 0)
            {
                Skip(card, disc.DisplayName, string.Join(" ", problems));
                return;
            }

            _discs[job] = disc;
            _services.RipQueue.Enqueue(job);
            ShowProgress(job, notes);
            var what = notes.Kind == LibraryKind.TvShow && notes.Episodes.Count > 0
                ? $"{notes.SeriesTitle} {EpisodeSlot.RangeOf(notes.Episodes)}"
                : notes.MovieTitle;
            AddLog($"{card.Device}: reading {disc.DisplayName} as {what} ({FreeSpace.Format(job.RequiredBytes)})"
                   + (job.HoldForReview ? notes is { IsClear: true, SaveAfterCheck: true } ? "; it is saved once its subtitles are checked." : notes.IsClear ? "; it will wait on the review list." : $"; held for a look: {notes.Flags[0]}" : "."));
            if (!job.HoldForReview) _planned[job.Id] = notes;
            if (plan.Remembered)
            {
                AddLog($"{disc.DisplayName} was saved before as {EpisodeSlot.RangeOf(notes.Episodes)}: it gets the same episodes again.");
                // Its old place: the next disc moves on only if this one ends past it.
                if (plan.NextEpisode is { } after && plan.NextSeason is { } afterSeason
                    && (afterSeason, after).CompareTo((NextSeasonValue, NextEpisodeValue)) > 0)
                    MoveNext(afterSeason, after, label);
            }
            else if (plan.NextEpisode is { } next && plan.NextSeason is { } season)
            {
                var last = label;
                var numbered = SessionProgress.DiscNumberOf(label);
                if (start is { IsLate: true } && numbered is { } number && DiscsAfter(label, number) is { Count: > 0 } after)
                {
                    // It went in after later discs of its box set: those carry on from it.
                    (season, next, var count) = RenumberOn(after, season, next, settled: start.Doubt is null, all: false);
                    last = after[^1].Label;
                    if (count > 0) AddLog($"{disc.DisplayName} comes before {count} disc(s) read earlier: their episodes are numbered on from it.");
                }
                // An unnumbered disc read again has its old place: the next disc still follows the last one.
                if (start is not { IsLate: true } || numbered is not null) MoveNext(season, next, last);
            }
        }
        finally
        {
            _planning.Release();
        }
    }

    /// <summary>
    /// After a disc's episodes were corrected, numbers the TV discs after it on the list (of the same show)
    /// on from its last episode, and the next disc to be inserted after those.
    /// </summary>
    internal void RenumberAfter(ReviewItemViewModel item)
    {
        if (item.LastRegularEpisode() is not { } last) return;
        ShowProgress(item.Job, item.Notes);
        var (season, episode) = GuideFor(item.SeriesTitle)?.NextAfter(last) ?? (last.Season, last.End + 1);
        // In the order of the discs, not of the list: with several drives a later disc can be read first.
        var listed = ListedDiscs();
        bool SameShow(ListedDisc d) => (d.Item is { IsTv: true } i ? i.SeriesTitle : d.Notes is { Kind: LibraryKind.TvShow } n ? n.SeriesTitle : null) is { } series
            ? AutoRipPlanner.SameName(series, item.SeriesTitle)
            : DiscOrder.SameSet(d.Label, item.DiscName) && d.Progress.State is not (DiscProgressState.Failed or DiscProgressState.Cancelled);
        var after = DiscOrder.Sort(listed.Where(d => d.Item == item || SameShow(d)), d => d.Label, d => listed.IndexOf(d))
            .SkipWhile(d => d.Item != item).Skip(1).ToList();
        (season, episode, var count) = RenumberOn(after, season, episode, settled: true, all: true);
        if (IsTv && AutoRipPlanner.SameName(SeriesTitle, item.SeriesTitle))
            MoveNext(season, episode, after.Count > 0 ? after[^1].Label : item.DiscName);
        AddLog(count > 0
            ? $"Renumbered {count} disc(s) after {item.DiscName}; the next disc starts at S{season:00}E{episode:00}."
            : $"The next disc starts at S{season:00}E{episode:00}.");
    }

    /// <summary>
    /// Season 00 numbers of a show spoken for by discs not saved yet: being read or saved, or waiting for
    /// review (except <paramref name="except"/>). Saved ones are read from the library folder.
    /// </summary>
    internal IReadOnlyList<TakenSpecial> TakenSpecials(string series, RipJob? except = null)
    {
        var name = series.Trim();
        var inQueue = _services.RipQueue.Jobs
            .Where(j => j.CanResume || j.State is not (RipJobState.Failed or RipJobState.Cancelled))
            .SelectMany(j => j.Titles.SelectMany(t => t.AllTargets))
            .Where(p => Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(p))) is { } show
                        && (show.Equals(name, StringComparison.OrdinalIgnoreCase) || show.StartsWith(name + " (", StringComparison.OrdinalIgnoreCase) || show.StartsWith(name + " [", StringComparison.OrdinalIgnoreCase)))
            .Select(SpecialNumbers.FromPath).OfType<TakenSpecial>();
        var held = Inbox.Where(i => i.Job != except && i.IsTv && string.Equals(i.SeriesTitle.Trim(), name, StringComparison.OrdinalIgnoreCase))
            .SelectMany(i => i.Episodes.Select(r => r.ToSlot()))
            .Where(slot => slot is { IsSpecial: true })
            .Select(slot => new TakenSpecial(slot!.Episode, slot.Title));
        // Held discs still being read: their names are only in their notes yet.
        var reading = ListedDiscs().Where(d => d.Job != except && d.Notes is { Kind: LibraryKind.TvShow } n && AutoRipPlanner.SameName(n.SeriesTitle, name))
            .SelectMany(d => d.Notes!.Episodes).Where(e => e.IsSpecial).Select(e => new TakenSpecial(e.Episode, e.Title));
        return inQueue.Concat(held).Concat(reading).ToList();
    }

    /// <summary>The Season 00 numbers already saved for a show, in its library folders.</summary>
    internal IReadOnlyList<TakenSpecial> SavedSpecials(SeriesName series)
    {
        var s = _services.Settings;
        return SpecialNumbers.InFolders(SpecialNumbers.FolderOf(s.ShowsRoot, series),
            s.RipOutput == RipOutput.Both ? SpecialNumbers.FolderOf(s.EffectiveShowsLosslessRoot, series) : null);
    }

    private static int? ParseInt(string? s) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    internal static string? ImdbIdOrNull(string? s) =>
        s?.Trim() is { Length: > 0 } id && System.Text.RegularExpressions.Regex.IsMatch(id, @"^tt\d{5,10}$") ? id : null;

    private void Skip(DriveCardViewModel card, string disc, string why)
    {
        Skipped++;
        AddLog($"{card.Device}: skipped {disc}: {why}.");
        card.QueueStatus = $"Skipped: {why}";
        if (EjectWhenDone) _ = EjectAsync(card.Device, $"{disc} skipped", why);
    }

    /// <summary>A disc read before: it stays in the drive with a Rip again button, unless it waits for review.</summary>
    private void Skip(DriveCardViewModel card, DiscInfo disc, string why, bool offerRipAgain = true)
    {
        Skipped++;
        AddLog($"{card.Device}: skipped {disc.DisplayName}: {why}.");
        card.QueueStatus = $"Skipped: {why}";
        if (!offerRipAgain)
        {
            if (EjectWhenDone) _ = EjectAsync(card.Device, $"{disc.DisplayName} skipped", why);
            return;
        }
        card.RipAgain = () =>
        {
            card.RipAgain = null;
            card.QueueStatus = null;
            _ = QueueDiscAsync(card, disc, force: true);
        };
    }

    /// <summary>A held rip was discarded: its disc is ripped again when it is next inserted.</summary>
    internal void Forget(RipJob job) => _history.Forget(job.Id);

    private void OnJobChanged(RipJob job)
    {
        UpdateInbox(job);
        _progress.UpdateIfListed(job);

        // Resumed after it failed: how it ends this time counts too.
        if (job.IsActive) _counted.Remove(job);
        if (job.State is RipJobState.Done or RipJobState.Failed && _counted.Add(job))
        {
            if (job.State == RipJobState.Done)
            {
                Saved++;
                _planned.TryRemove(job.Id, out var planned);
                _history.Saved(job.Id, job.SavedFiles,
                    job.Titles.Select(t => t.Output.LosslessRoot).OfType<string>().Prepend(job.Root).Distinct(StringComparer.Ordinal).ToList(),
                    RememberedNumbers.Of(ReviewNotes.FromJson(job.ReviewData) ?? planned));
                AddLog($"Saved {job.DiscName} as {RipQueue.DescribeOutput(job.Titles.Select(t => t.Output.Mode))}: {string.Join(", ", job.SavedFiles.Select(Path.GetFileName))}.");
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

    /// <summary>Lists a held disc on the review list, and takes it off once it is saved or discarded.</summary>
    private void UpdateInbox(RipJob job)
    {
        var item = Inbox.FirstOrDefault(i => i.Job == job);
        if (job.IsHeld)
        {
            if (item is null)
            {
                if (ReviewNotes.FromJson(job.ReviewData) is not { } notes) return;
                Inbox.Add(new ReviewItemViewModel(_services, this, job, notes));
                OnPropertyChanged(nameof(HasInbox));
            }
            else
            {
                item.Refresh();
            }
        }
        else if (item is not null)
        {
            Inbox.Remove(item);
            OnPropertyChanged(nameof(HasInbox));
        }
    }

    private async Task OnDiscFinishedAsync(RipJob job)
    {
        var card = Session.Drives.FirstOrDefault(c => c.Device == job.Device);
        var ok = job.State is RipJobState.Writing or RipJobState.Done or RipJobState.AwaitingReview;
        if (job.State == RipJobState.Cancelled)
        {
            if (card is not null) card.QueueStatus = "Cancelled";
            return;
        }

        if (ok)
        {
            AddLog($"{job.Device}: finished reading {job.DiscName}" + (IsBeingChecked(job) ? "; its subtitles are being checked." : job.IsHeld ? "; its names are waiting for review." : "."));
            if (_discs.TryRemove(job, out var disc)) _history.Add(disc, job.Id);
        }

        if (card is not null)
        {
            card.QueuePercent = 0;
            card.QueueStatus = ok
                ? (EjectWhenDone ? "Done: insert the next disc" : "Done")
                : $"Failed: {job.Error}";
        }
        if (EjectWhenDone)
            await EjectAsync(job.Device,
                ok ? $"{job.DiscName} is read" : $"{job.DiscName} failed",
                ok ? (IsBeingChecked(job) ? "Its subtitles are being checked. " : job.IsHeld ? "Its names are waiting for review. " : "") + NextDiscHint() : job.Error);
    }

    private static bool IsBeingChecked(RipJob job) =>
        job.IsHeld && ReviewNotes.FromJson(job.ReviewData) is { CheckSubtitles: true, SubtitleChecks.Count: 0 };

    private async Task EjectAsync(string device, string? title = null, string? body = null)
    {
        // Wait until no makemkvcon is using the drive, then open the tray.
        if (_services.RipQueue.IsDriveBusy(device)) return;
        var problem = await DiscEjector.EjectAsync(_services.Runner, device);
        if (problem is not null) AddLog(problem);
        _services.DriveMonitor.RescanNow();
        // A desktop notification, so a long session can go on with REWIND in the background.
        if (problem is null && title is not null && _services.Settings.NotifyOnEject)
        {
            var notifyProblem = await DesktopNotifier.NotifyAsync(_services.Runner, title, body ?? string.Empty);
            if (notifyProblem is not null) AddLog(notifyProblem);
        }
    }

    /// <summary>"Insert the next disc (S01E07 next)." for the show auto-rip is numbering.</summary>
    private string NextDiscHint() => IsTv && SeriesTitle.Length > 0
        ? $"Insert the next disc: it starts at S{NextSeasonValue:00}E{NextEpisodeValue:00}."
        : "Insert the next disc.";

    internal void AddLog(string line)
    {
        Log.Insert(0, $"{DateTime.Now:HH:mm} {line}");
        while (Log.Count > 200) Log.RemoveAt(Log.Count - 1);
    }
}
