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
    private readonly Dictionary<int, string> _episodeTitles = new();
    private string? _episodeKey;
    private bool _fillingNames;

    /// <summary>The show's episodes from the last TVmaze lookup, so another season fills in without a new lookup.</summary>
    private IReadOnlyList<TvEpisode>? _lookedUp;
    private bool _detecting;

    public RipViewModel(AppServices services, DiscSession session, IDialogService dialogs, Action<string> navigate)
    {
        _services = services;
        _dialogs = dialogs;
        _navigate = navigate;
        Session = session;
        Root = services.Settings.MoviesRoot;

        session.TitlesChanged += OnTitlesChanged;
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DiscSession.Disc)) FillFromDisc();
        };
        services.RipQueue.JobChanged += job => Dispatcher.UIThread.Post(() => OnJobChanged(job));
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

    public string FormatName => Session.Disc?.Type == DiscType.Dvd ? "DVD" : "Blu-ray";

    public string FormatNote => Session.Disc?.Type == DiscType.Dvd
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
            case nameof(Season):
                // Titles are per season: take the new season's from the last lookup, if there was one.
                _episodeTitles.Clear();
                if (_lookedUp is not null && ParseInt(Season) is >= 0 and var newSeason)
                    foreach (var (n, name) in TvMazeClient.SeasonTitles(_lookedUp, newSeason)) _episodeTitles[n] = name;
                // Rows are rebuilt for the new season. Clearing them one by one would rebuild the list
                // while it is being walked (each edit updates the preview), which threw.
                _episodeKey = null;
                UpdatePreview();
                break;
            case nameof(SeriesTitle) or nameof(SeriesImdbId) when !IsLookingUp:
                _lookedUp = null;
                UpdatePreview();
                break;
            case nameof(MovieTitle) or nameof(MovieYear) or nameof(ImdbId) or nameof(Edition)
                or nameof(SeriesTitle) or nameof(SeriesYear) or nameof(SeriesImdbId) or nameof(FirstEpisode) or nameof(SplitInto):
                UpdatePreview();
                break;
            case nameof(Root):
                UpdatePreview();
                UpdateFreeSpace();
                break;
        }
    }

    [RelayCommand]
    private async Task ChangeRoot()
    {
        var picked = await _dialogs.PickFolderAsync(IsTv ? "Shows folder" : "Movies folder", Root);
        if (picked is not null) Root = picked;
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
            var season = Math.Max(0, ParseInt(Season) ?? 1);
            var episodes = await tvmaze.EpisodesAsync(show.Id);
            var titles = TvMazeClient.SeasonTitles(episodes, season);
            if (string.IsNullOrWhiteSpace(SeriesTitle)) SeriesTitle = show.Name;
            if (string.IsNullOrWhiteSpace(SeriesYear) && show.Year is { } y) SeriesYear = y.ToString(CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(SeriesImdbId) && show.ImdbId is { } imdb) SeriesImdbId = imdb;
            _lookedUp = episodes;

            _episodeTitles.Clear();
            foreach (var (n, name) in titles) _episodeTitles[n] = name;
            FillEpisodeNames();
            var yearText = show.Year is { } sy ? $" ({sy})" : "";
            EpisodeNote = titles.Count == 0
                ? $"Found {show.Name}{yearText} on TVmaze, but it lists no episodes for season {season}."
                : $"Found {show.Name}{yearText} on TVmaze: {titles.Count} episodes in season {season}. Edit any title below.";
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
        OnPropertyChanged(nameof(FormatNote));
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
        _episodeTitles.Clear();
        _lookedUp = null;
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
            EpisodeTitles = _episodeTitles,
            EpisodeStyle = _services.Settings.EpisodeStyle,
            SplitInto = ParseInt(SplitInto) is >= 2 and <= 99 and var n ? n : null,
        };
        CanSplit = IsTv && titles.Count == 1;
        if (!CanSplit) request = request with { SplitInto = null };
        _plan = RipPlanner.Plan(request);
        UpdateEpisodeRows(request);

        OutputPaths.Clear();
        foreach (var p in _plan.SelectMany(p => p.AllTargets)) OutputPaths.Add(Path.GetRelativePath(Root, p));
        if (OutputPaths.Count == 0) OutputPaths.Add("Check at least one title");
        UpdateFreeSpace();
    }

    /// <summary>One editable row per episode file; rebuilt only when the episode numbers change, so typing keeps focus.</summary>
    private void UpdateEpisodeRows(RipRequest request)
    {
        var count = IsTv ? _plan.Sum(p => p.AllTargets.Count) : 0;
        var key = $"{request.Season}:{request.FirstEpisode}:{count}";
        if (key == _episodeKey) return;
        _episodeKey = key;
        Episodes.Clear();
        for (var i = 0; i < count; i++)
        {
            var number = request.FirstEpisode + i;
            Episodes.Add(new EpisodeRowViewModel(request.Season, number, _episodeTitles.GetValueOrDefault(number), OnEpisodeRenamed));
        }
    }

    /// <summary>Shows the looked-up titles in the rows, updating the preview once at the end.</summary>
    private void FillEpisodeNames()
    {
        _fillingNames = true;
        try
        {
            foreach (var row in Episodes.ToList()) row.Name = _episodeTitles.GetValueOrDefault(row.Number, string.Empty);
        }
        finally
        {
            _fillingNames = false;
        }
    }

    private void OnEpisodeRenamed(EpisodeRowViewModel row)
    {
        if (_fillingNames) return;
        if (string.IsNullOrWhiteSpace(row.Name)) _episodeTitles.Remove(row.Number);
        else _episodeTitles[row.Number] = row.Name.Trim();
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
