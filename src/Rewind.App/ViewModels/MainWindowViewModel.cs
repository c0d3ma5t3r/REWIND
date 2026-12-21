using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Rewind.App.Services;
using Rewind.Core.Drives;
using Rewind.Core.Keys;
using Rewind.Core.Tools;

namespace Rewind.App.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly AppServices _services;

    public MainWindowViewModel(AppServices services, IDialogService dialogs)
    {
        _services = services;
        Session = new DiscSession(services);

        var drives = new DrivesViewModel(services, Session, Navigate);
        var rip = new RipViewModel(services, Session, dialogs, Navigate);
        var batch = new BatchViewModel(services, Session);
        var settings = new SettingsViewModel(services, dialogs);
        settings.Saved += () => { RefreshKeys(); _ = ProbeToolsAsync(); batch.RefreshSettings(); };
        settings.KeysUpdateRequested += () => _ = UpdateKeysAsync(force: true);
        _settingsPage = settings;

        NavItems =
        [
            new NavItem("drives", "Drives", drives),
            new NavItem("rip", "Rip", rip),
            new NavItem("batch", "Batch", batch),
            new NavItem("player", "Player", new PlaceholderViewModel("Player",
                "Plays a disc or a file in mpv, with chapters, audio and subtitle tracks, controlled over mpv's IPC socket. Until then, Play main feature on the Drives screen opens the disc in mpv's own window.",
                "Milestone 4")),
            new NavItem("library", "Library", new PlaceholderViewModel("Library",
                "Browses the ripped files in the Movies and Shows folders, read with ffprobe, and opens, transcodes or burns them.",
                "Milestone 4")),
            new NavItem("burn", "Burn", new PlaceholderViewModel("Burn to disc",
                "Writes files to a blank DVD or BD as a data disc, a video DVD or a video Blu-ray, checking that they fit first.",
                "Milestone 7")),
            new NavItem("updates", "Updates", new PlaceholderViewModel("Updates",
                "Compares libbluray, mpv, HandBrake, Avalonia and MakeMKV with the pinned versions and the latest releases, shows their changelogs, counts down the MakeMKV beta key and downloads KEYDB.cfg from the FindVUK Online Database.",
                "Milestone 5")),
            new NavItem("settings", "Settings", settings),
        ];
        SelectedNav = NavItems[0];

        Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DiscSession.DrivesSummary)) OnPropertyChanged(nameof(DrivesSummary));
        };
        Session.Drives.CollectionChanged += (_, _) => _ = CheckAccessAsync();
        services.DriveMonitor.ScanFailed += ex => Dispatcher.UIThread.Post(() => ToolsSummary = $"Drive scan failed: {ex.Message}");
    }

    private readonly SettingsViewModel _settingsPage;

    public DiscSession Session { get; }

    public ObservableCollection<NavItem> NavItems { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPage))]
    public partial NavItem? SelectedNav { get; set; }

    public ViewModelBase? CurrentPage => SelectedNav?.Page;

    public string DrivesSummary => Session.DrivesSummary;

    [ObservableProperty] public partial string ToolsSummary { get; set; } = "Checking tools…";
    [ObservableProperty] public partial string ToolsHealth { get; set; } = string.Empty;
    [ObservableProperty] public partial string MakeMkvKeyText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool MakeMkvKeyFound { get; set; }
    [ObservableProperty] public partial string KeyDbText { get; set; } = string.Empty;
    [ObservableProperty] public partial string? KeyStatus { get; set; }
    [ObservableProperty] public partial string? AccessProblem { get; set; }
    [ObservableProperty] public partial string? AccessFix { get; set; }

    public bool HasAccessProblem => AccessProblem is not null;

    partial void OnAccessProblemChanged(string? value) => OnPropertyChanged(nameof(HasAccessProblem));

    public void Start()
    {
        _services.DriveMonitor.Start();
        RefreshKeys();
        _ = ProbeToolsAsync();
        _ = UpdateKeysAsync(force: false);
    }

    /// <summary>
    /// Refreshes the MakeMKV beta key and KEYDB.cfg in the background (see <see cref="KeySetup"/>),
    /// so ripping needs no manual key steps.
    /// </summary>
    private async Task UpdateKeysAsync(bool force)
    {
        KeyStatus = "Checking keys…";
        var report = await Task.Run(() => new KeySetup(_services.Http, _services.Settings).RunAsync(force));
        try { _services.SaveSettings(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        foreach (var line in new[] { report.BetaKey, report.KeyDb }.OfType<string>().Concat(report.Errors))
            _services.Log.Add(line);
        KeyStatus = report.Errors.Count > 0
            ? string.Join(" ", report.Errors)
            : string.Join(". ", new[] { report.BetaKey, report.KeyDb }.OfType<string>()) is { Length: > 0 } ok ? ok : null;
        RefreshKeys();
        _settingsPage.RefreshKeyDetails();
        _settingsPage.Message = KeyStatus;
    }

    public void Navigate(string key)
    {
        var item = NavItems.FirstOrDefault(n => n.Key == key);
        if (item is not null) SelectedNav = item;
    }

    private void RefreshKeys()
    {
        var key = KeyFiles.ReadMakeMkvKey();
        MakeMkvKeyFound = key.HasKey;
        MakeMkvKeyText = key.HasKey
            ? "Kept current from the MakeMKV forum."
            : "Not installed yet. REWIND fetches the public beta key at start-up.";

        var db = new[] { KeyFiles.MakeMkvKeyDb, KeyFiles.AacsKeyDb }.Select(KeyFiles.ReadKeyDb).FirstOrDefault(s => s.Exists);
        KeyDbText = db is null
            ? "Not installed yet. REWIND downloads it from FindVUK at start-up."
            : $"English · {db.Entries:N0} discs · {(_services.Settings.KeyDbChangedUtc ?? db.LastWriteUtc)!.Value.ToLocalTime():MMM d}";
    }

    private async Task ProbeToolsAsync()
    {
        var runner = _services.Runner;
        var s = _services.Settings;
        var makemkvTask = _services.Ripper.GetVersionAsync();
        var probes = await Task.WhenAll(
            ToolProbe.ProbeAsync(runner, "mpv", s.EffectiveMpv, "--version", ToolProbe.MpvVersion()),
            ToolProbe.ProbeAsync(runner, "HandBrakeCLI", "HandBrakeCLI", "--version", ToolProbe.HandBrakeVersion()),
            ToolProbe.ProbeAsync(runner, "ffprobe", "ffprobe", "-version", ToolProbe.FfprobeVersion()));

        string? makemkv;
        try { makemkv = await makemkvTask; }
        catch (Exception) { makemkv = null; }

        var all = new List<ToolStatus> { new("makemkvcon", makemkv is null ? null : "found", makemkv) };
        all.AddRange(probes);
        ToolsSummary = string.Join("   ", all.Select(t => t.Summary));
        var missing = all.Where(t => !t.Found).Select(t => t.Name).ToList();
        ToolsHealth = missing.Count == 0 ? "All tools found" : $"Missing: {string.Join(", ", missing)}";
    }

    private async Task CheckAccessAsync()
    {
        var drives = Session.Drives.Select(d => d.Drive).ToList();
        var report = await DriveAccess.CheckAsync(_services.Runner, drives);
        AccessProblem = report.CanAccess ? null : report.Problem;
        AccessFix = report.Fix;
    }
}
