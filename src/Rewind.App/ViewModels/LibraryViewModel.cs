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
    public string Group => Item.Group;
    public string KindLabel => Item.Kind switch
    {
        LibraryItemKind.Movie => "Movie",
        LibraryItemKind.Episode => "Episode",
        _ => "Extra",
    };
    public string SizeText => FormatSize(Item.SizeBytes);
    public string Folder => Path.GetDirectoryName(Item.Path) ?? string.Empty;
    public string Added => Item.ModifiedUtc.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.CurrentCulture);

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
/// The Library screen: the files in the Movies and Shows folders, recognised from their Jellyfin
/// names, with ffprobe's details for the selected one, and Play (in the Player) and Open folder.
/// </summary>
public sealed partial class LibraryViewModel : ViewModelBase
{
    private readonly AppServices _services;
    private readonly PlayerViewModel _player;
    private readonly Action<string> _navigate;
    private List<LibraryItemViewModel> _all = [];
    private CancellationTokenSource? _scan;

    public LibraryViewModel(AppServices services, PlayerViewModel player, Action<string> navigate)
    {
        _services = services;
        _player = player;
        _navigate = navigate;
    }

    public ObservableCollection<LibraryItemViewModel> Items { get; } = [];

    [ObservableProperty] public partial LibraryItemViewModel? Selected { get; set; }
    [ObservableProperty] public partial string Filter { get; set; } = string.Empty;
    [ObservableProperty] public partial string Summary { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsScanning { get; set; }
    [ObservableProperty] public partial string? Message { get; set; }

    public bool HasSelection => Selected is not null;
    public bool IsEmpty => !IsScanning && _all.Count == 0;
    public string Roots => $"{_services.Settings.MoviesRoot}  ·  {_services.Settings.ShowsRoot}";

    partial void OnFilterChanged(string value) => ApplyFilter();

    partial void OnSelectedChanged(LibraryItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        if (value is { Probed: false }) _ = ProbeAsync(value);
    }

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
        var keep = Selected;
        var words = Filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Items.Clear();
        foreach (var i in _all.Where(i => words.All(w => i.Name.Contains(w, StringComparison.OrdinalIgnoreCase))))
            Items.Add(i);
        Selected = keep is not null && Items.Contains(keep) ? keep : null;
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
