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
        { Kind: LibraryItemKind.Episode, Season: { } s, Episode: { } e } => string.Create(CultureInfo.InvariantCulture, $"S{s:00}E{e:00}") + Item.EndCode,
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

    /// <summary>What the latest check for skips found, or null before it is checked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDamaged), nameof(CheckText))]
    public partial Rewind.Core.Integrity.VideoCheck? Check { get; set; }

    /// <summary>"Checking… 40%" while it is checked or repaired.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CheckText))]
    public partial string? Working { get; set; }

    public bool IsDamaged => Check is { IsClean: false };

    public string? CheckText => Working ?? Check switch
    {
        null => null,
        { IsClean: true } c => $"Checked {c.CheckedAt.LocalDateTime:MMM d}: plays through without skips",
        var c => c.Summary,
    };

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
    private CancellationTokenSource? _checking;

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

    /// <summary>Files are being checked or one is being repaired; one job at a time.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckFilesCommand), nameof(RepairCommand))]
    [NotifyPropertyChangedFor(nameof(CheckButtonText))]
    public partial bool IsChecking { get; set; }

    public string CheckButtonText => IsChecking ? "Stop" : "Check for skips";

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
            foreach (var file in _all.Where(f => f.Working is null)) file.Check = _services.Checks.Find(file.Item.Path);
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

    /// <summary>
    /// Checks the listed files (the chosen movie, or the chosen season's episodes) for skips and damage,
    /// those never checked first, one at a time. Pressed again, it stops.
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task CheckFiles()
    {
        if (IsChecking)
        {
            _checking?.Cancel();
            return;
        }
        if (!_services.Checker.IsAvailable)
        {
            Message = "ffprobe was not found, so files can't be checked. Install ffmpeg, or use the AppImage, which includes it.";
            return;
        }
        var files = SelectedFiles.OrderBy(f => f.Check is not null).ToList();
        if (files.Count == 0) return;
        var cts = _checking = new CancellationTokenSource();
        IsChecking = true;
        Message = null;
        var damaged = 0;
        var done = 0;
        try
        {
            foreach (var file in files)
            {
                file.Working = "Checking… 0%";
                var progress = new Progress<double>(f => file.Working = $"Checking… {f * 100:0}%");
                var check = await Task.Run(() => _services.Checker.CheckAsync(file.Item.Path, null, progress, cts.Token), cts.Token);
                file.Working = null;
                file.Check = check;
                _services.Checks.Save(check);
                done++;
                if (!check.IsClean) damaged++;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Message = "Could not check the files: " + ex.Message;
        }
        finally
        {
            foreach (var file in files) file.Working = null;
            IsChecking = false;
            _checking = null;
        }
        if (Message is null && done > 0)
            Message = damaged == 0 ? $"Checked {done} file{(done == 1 ? "" : "s")}: no skips found."
                : $"{damaged} of {done} file{(done == 1 ? "" : "s")} skip or are damaged. Select one and press Repair, or rip its disc again.";
    }

    private bool CanRepair(LibraryItemViewModel? item) => !IsChecking;

    /// <summary>
    /// Makes a clean copy of a damaged file with HandBrake (see <see cref="Rewind.Core.Integrity.VideoRepairer"/>).
    /// The original is kept in the library's hidden .rewind-originals folder.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRepair))]
    private async Task Repair(LibraryItemViewModel? item)
    {
        if ((item ?? Selected) is not { } target) return;
        var cts = _checking = new CancellationTokenSource();
        IsChecking = true;
        Message = null;
        try
        {
            var details = await _services.Probe.ProbeAsync(target.Item.Path, cts.Token);
            var source = details?.Height is <= 576 ? Rewind.Core.Discs.DiscType.Dvd : Rewind.Core.Discs.DiscType.BluRay;
            target.Working = "Making a clean copy… 0%";
            var progress = new Progress<(string Step, double Fraction)>(p => target.Working = $"{p.Step}… {p.Fraction * 100:0}%");
            var root = LibraryRootOf(target.Item.Path);
            var result = await Task.Run(() => _services.Repairer.RepairAsync(target.Item.Path, root, source, progress, cts.Token), cts.Token);
            target.Working = null;
            target.Check = result.Check;
            var message = result.Check.IsClean
                ? $"Repaired {target.FileName}: it now plays through without skips. The damaged original is kept in the library's hidden {Rewind.Core.Integrity.VideoRepairer.OriginalsFolderName} folder until you delete it."
                : $"Made a new copy of {target.FileName}, but it still has problems: {result.Check.Summary}. The original is kept in the library's hidden {Rewind.Core.Integrity.VideoRepairer.OriginalsFolderName} folder. Ripping the disc again is the remaining fix.";
            // The file changed, so the list is read again; the repaired file stays chosen.
            await Refresh();
            if (SelectedFiles.FirstOrDefault(f => f.Item.Path == result.Path) is { } again) Selected = again;
            Message = message;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Message = $"Could not repair {target.FileName}: {ex.Message}";
        }
        finally
        {
            target.Working = null;
            IsChecking = false;
            _checking = null;
        }
    }

    /// <summary>The library folder a file is in, for the originals folder; the show or movie folder's parent otherwise.</summary>
    private string LibraryRootOf(string path)
    {
        var s = _services.Settings;
        var roots = new[] { s.MoviesRoot, s.ShowsRoot, s.EffectiveMoviesLosslessRoot, s.EffectiveShowsLosslessRoot }
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => Path.GetFullPath(r).TrimEnd(Path.DirectorySeparatorChar));
        var full = Path.GetFullPath(path);
        return roots.Where(r => full.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.Ordinal)).OrderByDescending(r => r.Length).FirstOrDefault()
            ?? Path.GetDirectoryName(Path.GetDirectoryName(full)) ?? Path.GetDirectoryName(full)!;
    }
}
