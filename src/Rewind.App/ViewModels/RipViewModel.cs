using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewind.App.Services;
using Rewind.Core.Discs;
using Rewind.Core.Metadata;
using Rewind.Core.Processes;
using Rewind.Core.Naming;
using Rewind.Core.Ripping;
using Rewind.Core.Transcode;
using Rewind.Core.Storage;

namespace Rewind.App.ViewModels;

public sealed partial class RipViewModel : ViewModelBase
{
    private readonly AppServices _services;
    private readonly IDialogService _dialogs;
    private readonly Action<string> _navigate;
    private readonly Dictionary<RipJob, RipJobViewModel> _jobVms = new();
    private DiscInfo? _filledFrom;
    private IReadOnlyList<PlannedTitle> _plan = Array.Empty<PlannedTitle>();
    private string? _episodeKey;
    private bool _rebuildingRows;

    /// <summary>The show's episodes from the last TVmaze lookup, in airing order with specials.</summary>
    private EpisodeGuide? _guide;
    private bool _detecting;

    public RipViewModel(AppServices services, DiscSession session, IDialogService dialogs, Action<string> navigate, AutoRipViewModel autoRip)
    {
        AutoRip = autoRip;
        _services = services;
        _dialogs = dialogs;
        _navigate = navigate;
        Session = session;
        Root = services.Settings.MoviesRoot;
        Output = services.Settings.RipOutput;

        session.TitlesChanged += OnTitlesChanged;
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DiscSession.Disc)) FillFromDisc();
        };
        services.RipQueue.JobChanged += job => Dispatcher.UIThread.Post(() => OnJobChanged(job));
        services.RipQueue.JobsCleared += cleared => Dispatcher.UIThread.Post(() =>
        {
            foreach (var vm in Jobs.Where(v => cleared.Contains(v.Job)).ToList()) Jobs.Remove(vm);
        });
        OnTitlesChanged();
    }

    public DiscSession Session { get; }

    public ObservableCollection<RipJobViewModel> Jobs { get; } = new();
    public ObservableCollection<string> OutputPaths { get; } = new();
    public ObservableCollection<TrackRow> AudioTracks { get; } = new();
    public ObservableCollection<TrackRow> SubtitleTracks { get; } = new();
    public ObservableCollection<EpisodeRowViewModel> Episodes { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMovie))]
    public partial bool IsTv { get; set; }

    public bool IsMovie
    {
        get => !IsTv;
        set => IsTv = !value;
    }

    [ObservableProperty] public partial string MovieTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string MovieYear { get; set; } = string.Empty;
    [ObservableProperty] public partial string ImdbId { get; set; } = string.Empty;
    [ObservableProperty] public partial string Edition { get; set; } = string.Empty;
    [ObservableProperty] public partial string SeriesTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string SeriesYear { get; set; } = string.Empty;
    [ObservableProperty] public partial string Season { get; set; } = "1";
    [ObservableProperty] public partial string FirstEpisode { get; set; } = "1";
    [ObservableProperty] public partial string SeriesImdbId { get; set; } = string.Empty;

    /// <summary>For one checked title holding several episodes: how many. Empty: rip it as one episode.</summary>
    [ObservableProperty] public partial string SplitInto { get; set; } = string.Empty;

    [ObservableProperty] public partial bool CanSplit { get; set; }
    [ObservableProperty] public partial string? EpisodeNote { get; set; }
    [ObservableProperty] public partial bool IsLookingUp { get; set; }
    [ObservableProperty] public partial string Root { get; set; }
    [ObservableProperty] public partial string FreeSpaceText { get; set; } = string.Empty;
    [ObservableProperty] public partial string? Problem { get; set; }

    /// <summary>Auto-rip and the review list, at the top of this screen.</summary>
    public AutoRipViewModel AutoRip { get; }

    public string FormatName => Session.Disc?.Type == DiscType.Dvd ? "DVD" : "Blu-ray";

    /// <summary>Lossless, a smaller HEVC copy, or both; starts at the Settings choice.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutputLossless), nameof(OutputSmaller), nameof(OutputBoth), nameof(OutputNote))]
    public partial RipOutput Output { get; set; }

    public bool OutputLossless
    {
        get => Output == RipOutput.Lossless;
        set { if (value) Output = RipOutput.Lossless; else OnPropertyChanged(); }
    }

    public bool OutputSmaller
    {
        get => Output == RipOutput.Smaller;
        set { if (value) Output = RipOutput.Smaller; else OnPropertyChanged(); }
    }

    public bool OutputBoth
    {
        get => Output == RipOutput.Both;
        set { if (value) Output = RipOutput.Both; else OnPropertyChanged(); }
    }

    /// <summary>What the chosen output means for this disc.</summary>
    public string OutputNote => Output switch
    {
        RipOutput.Lossless => FormatNote,
        RipOutput.Smaller => SmallerNote,
        _ => $"{BothNote}. {SmallerNote}",
    };

    private string SmallerNote => Session.Disc?.Type == DiscType.Dvd
        ? "HEVC 10-bit, deinterlaced · about half the size · often under an hour"
        : "HEVC 10-bit · about a quarter to a third of the size · takes hours per movie";

    private string BothNote => $"Smaller copy in {Path.GetFileName(Path.TrimEndingDirectorySeparator(Root))}, lossless in {Path.GetFileName(LosslessRoot)}";

    /// <summary>Where lossless copies go when ripping both: the Settings folder, or "(lossless)" beside a folder picked here.</summary>
    private string LosslessRoot
    {
        get
        {
            var s = _services.Settings;
            if (Root == s.MoviesRoot) return s.EffectiveMoviesLosslessRoot;
            if (Root == s.ShowsRoot) return s.EffectiveShowsLosslessRoot;
            return OutputPlan.DefaultLosslessRoot(Root);
        }
    }

    private string FormatNote => Session.Disc?.Type == DiscType.Dvd
        ? "MPEG-2 kept, all chosen tracks"
        : "No quality loss, all chosen tracks";

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        switch (e.PropertyName)
        {
            case nameof(IsTv):
                Root = IsTv ? _services.Settings.ShowsRoot : _services.Settings.MoviesRoot;
                if (IsTv) DetectEpisodes();
                UpdatePreview();
                break;
            case nameof(Season) or nameof(FirstEpisode):
                // The episode rows are numbered again from the new start (UpdatePreview rebuilds them).
                UpdatePreview();
                break;
            case nameof(SeriesTitle) or nameof(SeriesImdbId) when !IsLookingUp:
                _guide = null;
                _episodeKey = null;
                UpdatePreview();
                break;
            case nameof(MovieTitle) or nameof(MovieYear) or nameof(ImdbId) or nameof(Edition)
                or nameof(SeriesTitle) or nameof(SeriesYear) or nameof(SeriesImdbId) or nameof(SplitInto):
                UpdatePreview();
                break;
            case nameof(Output):
                UpdatePreview();
                break;
            case nameof(Root):
                OnPropertyChanged(nameof(OutputNote));
                UpdatePreview();
                UpdateFreeSpace();
                break;
        }
    }

    [RelayCommand]
    private async Task ChangeRoot()
    {
        var picked = await _dialogs.PickFolderAsync(IsTv ? "Shows folder" : "Movies folder", Root);
        if (picked is null) return;

        // The folder is kept as the Movies or Shows folder (as in Settings), so the next disc uses it too.
        var s = _services.Settings;
        if (IsTv) s.ShowsRoot = picked;
        else s.MoviesRoot = picked;
        try { _services.SaveSettings(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = $"Could not save settings: {ex.Message}"; }
        Root = picked;
        AutoRip.RefreshSettings();
        SettingsChanged?.Invoke();
    }

    /// <summary>Raised when this screen changes a setting, so the Settings screen shows it.</summary>
    public event Action? SettingsChanged;

    /// <summary>Settings were saved: pick up the Movies or Shows folder and the default output.</summary>
    public void RefreshSettings()
    {
        var s = _services.Settings;
        Root = IsTv ? s.ShowsRoot : s.MoviesRoot;
        Output = s.RipOutput;
        OnPropertyChanged(nameof(OutputNote));
        UpdatePreview();
    }

    [RelayCommand]
    private void GoDrives() => _navigate("drives");

    /// <summary>
    /// Checks the titles that look like episodes and unchecks the rest, or, when one long title holds
    /// them all, checks it and suggests how many episodes to split it into.
    /// </summary>
    [RelayCommand]
    private void DetectEpisodes()
    {
        var rows = Session.AllTitles.ToList();
        var guess = EpisodeDetector.Detect(rows.Select(r => r.Title).ToList());
        if (guess.Layout == EpisodeLayout.None)
        {
            EpisodeNote = "No episodes found: check the titles to rip. One title with chapter marks can be split into episodes.";
            return;
        }

        var ids = guess.Episodes.Select(t => t.Id).ToHashSet();
        _detecting = true;
        try
        {
            foreach (var r in rows) r.IsChecked = ids.Contains(r.Id);
        }
        finally
        {
            _detecting = false;
        }

        if (guess.Layout == EpisodeLayout.SeparateTitles)
        {
            SplitInto = string.Empty;
            var playAll = guess.PlayAll.Count > 0 ? $" Skipped title {string.Join(", ", guess.PlayAll.Select(t => t.Id.ToString("00", CultureInfo.InvariantCulture)))}, which plays them all." : "";
            EpisodeNote = $"Found {guess.Episodes.Count} episodes, one per title, in disc order.{playAll}";
        }
        else
        {
            SplitInto = guess.SuggestedSplit.ToString(CultureInfo.InvariantCulture);
            var t = guess.Episodes[0];
            EpisodeNote = $"All episodes are in title {t.Id:00} ({t.Duration.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)}, {t.Chapters} chapters). It is split at chapter marks; set how many episodes it holds.";
        }
        UpdateTracks();
        UpdatePreview();
    }

    /// <summary>Fills in episode titles for the season from TVmaze, and the series year and IMDb id when empty.</summary>
    [RelayCommand]
    private async Task LookUpEpisodes()
    {
        if (string.IsNullOrWhiteSpace(SeriesTitle) && string.IsNullOrWhiteSpace(SeriesImdbId))
        {
            EpisodeNote = "Type the series name or IMDb id first.";
            return;
        }
        IsLookingUp = true;
        try
        {
            var tvmaze = new TvMazeClient(_services.Http);
            var show = await tvmaze.FindShowAsync(SeriesTitle, Blank(SeriesImdbId));
            if (show is null)
            {
                EpisodeNote = $"TVmaze has no show named \"{SeriesTitle.Trim()}\". Check the spelling, or type its IMDb id.";
                return;
            }
            var episodes = await tvmaze.EpisodesAsync(show.Id);
            if (string.IsNullOrWhiteSpace(SeriesTitle)) SeriesTitle = show.Name;
            if (string.IsNullOrWhiteSpace(SeriesYear) && show.Year is { } y) SeriesYear = y.ToString(CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(SeriesImdbId) && show.ImdbId is { } imdb) SeriesImdbId = imdb;
            _guide = new EpisodeGuide(episodes);
            _episodeKey = null;

            var yearText = show.Year is { } sy ? $" ({sy})" : "";
            var start = $"S{Math.Max(0, ParseInt(Season) ?? 1):00}E{Math.Max(1, ParseInt(FirstEpisode) ?? 1):00}";
            EpisodeNote = _guide.Slots.Count == 0
                ? $"Found {show.Name}{yearText} on TVmaze, but it lists no episodes."
                : $"Found {show.Name}{yearText} on TVmaze. Episodes follow airing order from {start}, into the next season and past specials; edit any row.";
            UpdatePreview();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            EpisodeNote = ex is TaskCanceledException ? "TVmaze did not answer in time." : $"Could not reach TVmaze: {ex.Message}";
        }
        finally
        {
            IsLookingUp = false;
        }
    }

    [RelayCommand]
    private void OpenTvMaze()
    {
        if (_services.Runner.Resolve("xdg-open") is not { } open) return;
        try { _services.Runner.StartDetached(new ProcessSpec(open, TvMazeClient.CreditUrl)); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    [RelayCommand]
    private void StartRip()
    {
        if (Session.Selected is not { } card || _plan.Count == 0)
        {
            Problem = "Check at least one title.";
            return;
        }

        var job = new RipJob(card.Device, Session.DiscName, Root, _plan);
        var problems = _services.RipQueue.Check(job);
        if (problems.Count > 0)
        {
            Problem = string.Join(Environment.NewLine, problems);
            return;
        }
        Problem = null;
        if (Session.Disc is { } disc) AutoRip.Track(job, disc);
        _services.RipQueue.Enqueue(job);
    }

    private void OnTitlesChanged()
    {
        foreach (var t in Session.AllTitles)
        {
            t.PropertyChanged -= OnTitleChecked;
            t.PropertyChanged += OnTitleChecked;
        }
        OnPropertyChanged(nameof(FormatName));
        OnPropertyChanged(nameof(OutputNote));
        UpdateTracks();
        UpdatePreview();
        UpdateFreeSpace();
    }

    private void OnTitleChecked(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TitleRowViewModel.IsChecked) || _detecting) return;
        UpdateTracks();
        UpdatePreview();
    }

    /// <summary>Starts the name fields from the disc name the first time a disc is shown.</summary>
    private void FillFromDisc()
    {
        var disc = Session.Disc;
        if (disc is null || ReferenceEquals(disc, _filledFrom)) return;
        _filledFrom = disc;
        var guess = JellyfinNamer.TitleFromLabel(disc.Name ?? disc.VolumeLabel);
        if (string.IsNullOrWhiteSpace(guess)) guess = disc.Name ?? string.Empty;
        MovieTitle = guess;
        SeriesTitle = guess;
        MovieYear = SeriesYear = ImdbId = Edition = SeriesImdbId = SplitInto = string.Empty;
        Season = FirstEpisode = "1";
        _guide = null;
        _episodeKey = null;
        EpisodeNote = null;
        Problem = null;
        if (IsTv) DetectEpisodes();
    }

    private void UpdateTracks()
    {
        AudioTracks.Clear();
        SubtitleTracks.Clear();
        var title = Session.AllTitles.FirstOrDefault(t => t.IsChecked && t.IsMain)?.Title
                    ?? Session.AllTitles.FirstOrDefault(t => t.IsChecked)?.Title;
        if (title is null) return;
        var langs = _services.Settings.PreferredLanguages;
        var commentary = _services.Settings.IncludeCommentary;
        foreach (var a in title.Audio) AudioTracks.Add(new TrackRow(a.Label, TrackPreferences.IsPreferred(a, langs, commentary)));
        foreach (var s in title.Subtitles) SubtitleTracks.Add(new TrackRow(s.Label, TrackPreferences.IsPreferred(s, langs, commentary)));
    }

    private void UpdatePreview()
    {
        var titles = Session.AllTitles.Where(t => t.IsChecked).Select(t => t.Title).ToList();
        var request = new RipRequest
        {
            Kind = IsTv ? LibraryKind.TvShow : LibraryKind.Movie,
            Titles = titles,
            Root = Root,
            MainTitleId = Session.Disc?.MainFeature?.Id,
            Movie = new MovieName(MovieTitle, ParseInt(MovieYear), Blank(ImdbId), Blank(Edition)),
            Series = new SeriesName(SeriesTitle, ParseInt(SeriesYear), ImdbIdOrNull(SeriesImdbId)),
            Season = Math.Max(0, ParseInt(Season) ?? 1),
            FirstEpisode = Math.Max(1, ParseInt(FirstEpisode) ?? 1),
            EpisodeStyle = _services.Settings.EpisodeStyle,
            SplitInto = ParseInt(SplitInto) is >= 2 and <= 99 and var n ? n : null,
            Output = Output,
            LosslessRoot = LosslessRoot,
            Source = Session.Disc?.Type ?? DiscType.BluRay,
        };
        CanSplit = IsTv && titles.Count == 1;
        if (!CanSplit) request = request with { SplitInto = null };
        if (IsTv)
        {
            UpdateEpisodeRows(request);
            var slots = Episodes.Select(r => r.ToSlot()).ToList();
            if (slots.All(x => x is not null)) request = request with { Episodes = slots.Select(x => x!).ToList() };
        }
        _plan = RipPlanner.Plan(request);

        OutputPaths.Clear();
        // Ripping both: shown from the folder above, so "Movies/…" and "Movies (lossless)/…" read side by side.
        var shownFrom = Output == RipOutput.Both ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Root)) ?? Root : Root;
        foreach (var p in _plan.SelectMany(p => p.AllTargets)) OutputPaths.Add(Path.GetRelativePath(shownFrom, p));
        if (OutputPaths.Count == 0) OutputPaths.Add("Check at least one title");
        UpdateFreeSpace();
    }

    /// <summary>
    /// One editable row per episode file, numbered from the start episode: along TVmaze's airing order
    /// after a lookup (into the next season, past specials that don't match a title's length), otherwise
    /// counting up in one season. Rebuilt only when the start, the titles or the lookup change, so edits
    /// and typing focus are kept.
    /// </summary>
    private void UpdateEpisodeRows(RipRequest request)
    {
        var lengths = EpisodeLengths(request);
        var key = $"{request.Season}:{request.FirstEpisode}:{string.Join(',', lengths.Select(l => (long)l.TotalSeconds))}:{_guide?.GetHashCode()}";
        if (key == _episodeKey) return;
        _episodeKey = key;

        var matches = _guide?.Assign(request.Season, request.FirstEpisode, lengths)
                      ?? EpisodeGuide.Sequential(request.Season, request.FirstEpisode, lengths);
        _rebuildingRows = true;
        try
        {
            Episodes.Clear();
            foreach (var m in matches) Episodes.Add(new EpisodeRowViewModel(m, OnEpisodeEdited));
        }
        finally
        {
            _rebuildingRows = false;
        }
    }

    /// <summary>The length of each episode file: each checked title, or one title split in equal shares.</summary>
    private static List<TimeSpan> EpisodeLengths(RipRequest request) =>
        request.SplitInto is >= 2 and var n && request.Titles.Count == 1
            ? Enumerable.Repeat(request.Titles[0].Duration / n, n).ToList()
            : request.Titles.OrderBy(t => t.Id).Select(t => t.Duration).ToList();

    private void OnEpisodeEdited()
    {
        if (_rebuildingRows) return;
        UpdatePreview();
    }

    private static string? ImdbIdOrNull(string? s) =>
        Blank(s) is { } id && System.Text.RegularExpressions.Regex.IsMatch(id, @"^tt\d{5,10}$") ? id : null;

    private void UpdateFreeSpace()
    {
        var free = FreeSpace.GetAvailableBytes(Root);
        var need = (long)(_plan.Sum(p => p.Title.SizeBytes) * 1.02);
        var freeText = free is { } f ? $"{FreeSpace.Format(f)} free" : "free space unknown";
        FreeSpaceText = need > 0 ? $"Jellyfin naming · needs {FreeSpace.Format(need)} · {freeText}" : $"Jellyfin naming · {freeText}";
    }

    /// <summary>Takes saved, failed and cancelled rips off the queue.</summary>
    [RelayCommand]
    private void ClearFinishedJobs() => _services.RipQueue.ClearFinished();

    private void OnJobChanged(RipJob job)
    {
        if (!_jobVms.TryGetValue(job, out var vm))
        {
            vm = new RipJobViewModel(job, _services.RipQueue);
            _jobVms[job] = vm;
            Jobs.Insert(0, vm);
        }
        vm.Refresh();
    }

    private static int? ParseInt(string? s) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
