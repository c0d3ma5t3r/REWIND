using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewind.App.Services;
using Rewind.Core.Library;
using Rewind.Core.Processes;

namespace Rewind.App.ViewModels;

/// <summary>A file on the Library screen. Details come from ffprobe the first time it is selected.</summary>
public sealed partial class LibraryItemViewModel(LibraryItem item) : ObservableObject
{
    public LibraryItem Item { get; } = item;
    public string Name => Item.DisplayName;

    /// <summary>The file within its movie or series: "S01E02", "Movie", or an extra's name.</summary>
    public string ShortName => Item switch
    {
        { Kind: LibraryItemKind.Episode, Season: { } s, Episode: { } e } => string.Create(CultureInfo.InvariantCulture, $"S{s:00}E{e:00}"),
        { Kind: LibraryItemKind.Movie } => "Movie",
        _ => Item.Title,
    };

    /// <summary>What to call it beside its <see cref="Code"/>: an episode's name, "Movie", or an extra's name.</summary>
    public string ListName => Item.Kind == LibraryItemKind.Episode ? Item.EpisodeName ?? string.Empty : ShortName;

    /// <summary>"S01E02"; null for anything but an episode.</summary>
    public string? Code => Item.Kind == LibraryItemKind.Episode ? ShortName : null;

    public string FileName => Path.GetFileName(Item.Path);
    public string SizeText => FormatSize(Item.SizeBytes);
    public string Folder => Path.GetDirectoryName(Item.Path) ?? string.Empty;

    [ObservableProperty] public partial string? Details { get; set; }

    public bool Probed { get; set; }

    internal static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0 'GB'", CultureInfo.InvariantCulture),
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0 'MB'", CultureInfo.InvariantCulture),
        _ => (bytes / 1024.0).ToString("0 'KB'", CultureInfo.InvariantCulture),
    };
}

/// <summary>
/// The Library screen: a cover for each movie and series in the Movies and Shows folders, recognised
/// from their Jellyfin names. The chosen one lists its files, with ffprobe's details for the selected
/// file, Play (in the Player) and Open folder.
/// </summary>
public sealed partial class LibraryViewModel : ViewModelBase
{
    private readonly AppServices _services;
    private readonly PlayerViewModel _player;
    private readonly Action<string> _navigate;
    private List<LibraryItemViewModel> _all = [];
    private List<LibraryTitleViewModel> _titles = [];
    private int _columns = 4;
    private CancellationTokenSource? _scan;

    public LibraryViewModel(AppServices services, PlayerViewModel player, Action<string> navigate)
    {
        _services = services;
        _player = player;
        _navigate = navigate;
    }

    public ObservableCollection<LibraryRow> MovieRows { get; } = [];
    public ObservableCollection<LibraryRow> ShowRows { get; } = [];

    /// <summary>"7 movies, 84.8 GB", beside each heading. Null hides the section.</summary>
    [ObservableProperty] public partial string? MoviesText { get; set; }
    [ObservableProperty] public partial string? ShowsText { get; set; }

    [ObservableProperty] public partial bool NothingMatches { get; set; }

    [ObservableProperty] public partial IReadOnlyList<LibrarySeason> Seasons { get; set; } = [];
    [ObservableProperty] public partial bool HasSeveralSeasons { get; set; }

    /// <summary>The season list's selection, which it clears whenever its seasons are swapped (see <see cref="ListSelection"/>).</summary>
    public LibrarySeason? SeasonSelection
    {
        get => SelectedSeason;
        set { if (value is not null) SelectedSeason = value; }
    }

    /// <summary>The chosen series' season whose episodes are listed.</summary>
    [ObservableProperty] public partial LibrarySeason? SelectedSeason { get; set; }

    [ObservableProperty] public partial LibraryTitleViewModel? SelectedTitle { get; set; }

    [ObservableProperty] public partial LibraryItemViewModel? Selected { get; set; }
    [ObservableProperty] public partial string Filter { get; set; } = string.Empty;
    [ObservableProperty] public partial string Summary { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsScanning { get; set; }
    [ObservableProperty] public partial string? Message { get; set; }

    /// <summary>The chosen title's files, for the list beside the covers.</summary>
    [ObservableProperty] public partial IReadOnlyList<LibraryItemViewModel> SelectedFiles { get; set; } = [];

    /// <summary>The list's selection. A list clears it whenever its files are swapped, which must not clear <see cref="Selected"/>.</summary>
    public LibraryItemViewModel? ListSelection
    {
        get => Selected;
        set { if (value is not null) Selected = value; }
    }

    public bool HasSelection => SelectedTitle is not null;
    public bool IsEmpty => !IsScanning && _all.Count == 0;
    public string Roots => $"From {_services.Settings.MoviesRoot} and {_services.Settings.ShowsRoot}. Change the folders in Settings.";

    /// <summary>All, movies or shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAll), nameof(ShowMovies), nameof(ShowShows))]
    public partial bool? OnlyShows { get; set; }

    public bool ShowAll
    {
        get => OnlyShows is null;
        set { if (value) OnlyShows = null; }
    }

    public bool ShowMovies
    {
        get => OnlyShows == false;
        set { if (value) OnlyShows = false; }
    }

    public bool ShowShows
    {
        get => OnlyShows == true;
        set { if (value) OnlyShows = true; }
    }

    /// <summary>Covers side by side; the view sets it from its width.</summary>
    public int Columns
    {
        get => _columns;
        set
        {
            if (value < 1 || !SetProperty(ref _columns, value)) return;
            ApplyFilter();
        }
    }

    partial void OnFilterChanged(string value) => ApplyFilter();

    partial void OnOnlyShowsChanged(bool? value) => ApplyFilter();

    partial void OnSelectedTitleChanged(LibraryTitleViewModel? oldValue, LibraryTitleViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
        OnPropertyChanged(nameof(HasSelection));
        // Refreshing keeps the chosen episode when it is still there.
        var season = newValue?.Seasons.FirstOrDefault(s => Selected is not null && s.Files.Contains(Selected)) ?? newValue?.Seasons[0];
        Seasons = newValue?.Seasons ?? [];
        HasSeveralSeasons = Seasons.Count > 1;
        SelectedSeason = season;
        OnPropertyChanged(nameof(SeasonSelection));
        if (season is null) Selected = null;
        OnPropertyChanged(nameof(ListSelection));
    }

    partial void OnSelectedSeasonChanged(LibrarySeason? value)
    {
        OnPropertyChanged(nameof(SeasonSelection));
        SelectedFiles = value?.Files ?? [];
        if (value is null) return;
        if (Selected is null || !value.Files.Contains(Selected)) Selected = value.Files[0];
        OnPropertyChanged(nameof(ListSelection));
    }

    partial void OnSelectedChanged(LibraryItemViewModel? value)
    {
        OnPropertyChanged(nameof(ListSelection));
        if (value is { Probed: false }) _ = ProbeAsync(value);
    }

    [RelayCommand]
    private void Choose(LibraryTitleViewModel title) => SelectedTitle = title;

    /// <summary>Scans the library folders again (each time the screen is opened, and on Refresh).</summary>
    [RelayCommand]
    public async Task Refresh()
    {
        if (_scan is not null) await _scan.CancelAsync();
        var cts = _scan = new CancellationTokenSource();
        IsScanning = true;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Roots));
        try
        {
            var s = _services.Settings;
            var items = await Task.Run(() => LibraryScanner.Scan(s.MoviesRoot, s.ShowsRoot, cts.Token), cts.Token);
            // Keep details already read for files that did not change.
            var old = _all.ToDictionary(i => i.Item.Path);
            _all = items.Select(i => old.TryGetValue(i.Path, out var o) && o.Item == i ? o : new LibraryItemViewModel(i)).ToList();
            var byPath = _all.ToDictionary(i => i.Item.Path);
            _titles = LibraryTitle.Group(items).Select(t => new LibraryTitleViewModel(t, t.Files.Select(f => byPath[f.Path]).ToList())).ToList();
            var movies = items.Count(i => i.Kind == LibraryItemKind.Movie);
            var episodes = items.Count(i => i.Kind == LibraryItemKind.Episode);
            var extras = items.Count(i => i.Kind == LibraryItemKind.Extra);
            Summary = $"{movies} movie{(movies == 1 ? "" : "s")} · {episodes} episode{(episodes == 1 ? "" : "s")} · {extras} extra{(extras == 1 ? "" : "s")} · {LibraryItemViewModel.FormatSize(items.Sum(i => i.SizeBytes))}";
            Message = _services.Probe.IsAvailable ? null : "ffprobe was not found, so lengths and tracks are not shown. Install ffmpeg to see them.";
            ApplyFilter();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (_scan == cts)
            {
                IsScanning = false;
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    private void ApplyFilter()
    {
        var words = Filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = _titles
            .Where(t => (OnlyShows is null || t.Title.IsShow == OnlyShows) && words.All(w => t.Heading.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        MoviesText = Fill(MovieRows, shown.Where(t => !t.Title.IsShow).ToList(), "movie");
        ShowsText = Fill(ShowRows, shown.Where(t => t.Title.IsShow).ToList(), "show");
        NothingMatches = _titles.Count > 0 && shown.Count == 0;
        // A refresh makes new covers: find the chosen one again by what it is.
        var keep = SelectedTitle?.Title;
        SelectedTitle = (keep is null ? null : shown.FirstOrDefault(t => t.Title.IsShow == keep.IsShow && t.Heading == SelectedTitle!.Heading)) ?? shown.FirstOrDefault();
    }

    private string? Fill(ObservableCollection<LibraryRow> rows, List<LibraryTitleViewModel> titles, string what)
    {
        rows.Clear();
        foreach (var row in titles.Chunk(Columns)) rows.Add(new LibraryRow(row, Columns));
        return titles.Count == 0 ? null : $"{titles.Count} {what}{(titles.Count == 1 ? "" : "s")}, {LibraryItemViewModel.FormatSize(titles.Sum(t => t.Title.SizeBytes))}";
    }

    private async Task ProbeAsync(LibraryItemViewModel item)
    {
        item.Probed = true;
        item.Details = "Reading…";
        var details = await _services.Probe.ProbeAsync(item.Item.Path);
        item.Details = details?.Summary ?? (_services.Probe.IsAvailable ? "ffprobe could not read this file." : null);
    }

    [RelayCommand]
    private async Task Play(LibraryItemViewModel? item)
    {
        if ((item ?? Selected) is not { } target) return;
        _navigate("player");
        await _player.PlayFileAsync(target.Item.Path);
    }

    [RelayCommand]
    private void OpenFolder(LibraryItemViewModel? item)
    {
        if ((item ?? Selected) is not { } target) return;
        var open = _services.Runner.Resolve("xdg-open");
        if (open is null)
        {
            Message = "xdg-open was not found, so the folder cannot be opened.";
            return;
        }
        try { _services.Runner.StartDetached(new ProcessSpec(open, target.Folder)); }
        catch (Exception ex) { Message = $"Could not open {target.Folder}: {ex.Message}"; }
    }
}
