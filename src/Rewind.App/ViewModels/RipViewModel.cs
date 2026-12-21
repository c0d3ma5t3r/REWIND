using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewind.App.Services;
using Rewind.Core.Discs;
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
                UpdatePreview();
                break;
            case nameof(MovieTitle) or nameof(MovieYear) or nameof(ImdbId) or nameof(Edition)
                or nameof(SeriesTitle) or nameof(SeriesYear) or nameof(Season) or nameof(FirstEpisode):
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
        if (e.PropertyName != nameof(TitleRowViewModel.IsChecked)) return;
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
        MovieYear = SeriesYear = ImdbId = Edition = string.Empty;
        Season = FirstEpisode = "1";
        Problem = null;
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
            Series = new SeriesName(SeriesTitle, ParseInt(SeriesYear)),
            Season = Math.Max(0, ParseInt(Season) ?? 1),
            FirstEpisode = Math.Max(1, ParseInt(FirstEpisode) ?? 1),
        };
        _plan = RipPlanner.Plan(request);

        OutputPaths.Clear();
        foreach (var p in _plan) OutputPaths.Add(Path.GetRelativePath(Root, p.TargetPath));
        if (OutputPaths.Count == 0) OutputPaths.Add("Check at least one title");
        UpdateFreeSpace();
    }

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
