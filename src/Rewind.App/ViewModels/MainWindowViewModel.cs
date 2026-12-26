using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Rewind.App.Controls;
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

        var player = new PlayerViewModel(services, Session, dialogs);
        var drives = new DrivesViewModel(services, Session, player, OpenFromDrives);
        var autoRip = new AutoRipViewModel(services, Session);
        var rip = new RipViewModel(services, Session, dialogs, Navigate, autoRip);
        _ripPage = rip;
        var library = new LibraryViewModel(services, player, Navigate);
        var settings = new SettingsViewModel(services, dialogs);
        var updates = new UpdatesViewModel(services, () => UpdateKeysAsync(force: true));
        _updatesPage = updates;
        settings.Saved += () => { RefreshKeys(); _ = ProbeToolsAsync(); autoRip.RefreshSettings(); rip.RefreshSettings(); drives.RefreshTracks(); };
        rip.SettingsChanged += settings.ReloadFolders;
        autoRip.SettingsChanged += () => { settings.ReloadOutput(); rip.RefreshSettings(); };
        settings.KeysUpdateRequested += () => _ = UpdateKeysAsync(force: true);
        _settingsPage = settings;

        NavItems =
        [
            new NavItem("drives", "Drives", Icons.Drives, drives),
            new NavItem("rip", "Rip", Icons.Rip, rip),
            new NavItem("library", "Library", Icons.Library, library),
            new NavItem("player", "Player", Icons.Play, player),
            new NavItem("burn", "Burn", Icons.Burn, new BurnViewModel(Session)),
            // The rail puts the last two at the bottom (RailPanel.BottomCount in MainWindow.axaml).
            new NavItem("updates", "Updates", Icons.Refresh, updates),
            new NavItem("settings", "Settings", Icons.Settings, settings),
        ];
        SelectedNav = NavItems[0];
        SetBadge("updates", updates.UpdateCount);
        updates.UpdateCountChanged += n => SetBadge("updates", n);
        // Discs whose subtitles are still being checked don't need anyone yet.
        void ShowWaiting() => SetBadge("rip", autoRip.Inbox.Count(i => !i.IsChecking));
        ShowWaiting();
        autoRip.Inbox.CollectionChanged += (_, _) => ShowWaiting();
        autoRip.ChecksChanged += ShowWaiting;

        Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DiscSession.DrivesSummary)) OnPropertyChanged(nameof(DrivesSummary));
        };
        Session.Drives.CollectionChanged += (_, _) => _ = CheckAccessAsync();
        services.DriveMonitor.ScanFailed += ex => Dispatcher.UIThread.Post(() => DriveScanProblem = $"Drive scan failed: {ex.Message}");
        services.DriveMonitor.DrivesChanged += _ => Dispatcher.UIThread.Post(() => DriveScanProblem = null);
    }

    private void SetBadge(string key, int count) =>
        NavItems.First(n => n.Key == key).Badge = count > 0 ? count.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;

    private readonly SettingsViewModel _settingsPage;
    private readonly RipViewModel _ripPage;
    private readonly UpdatesViewModel _updatesPage;

    public DiscSession Session { get; }

    public ObservableCollection<NavItem> NavItems { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPage))]
    public partial NavItem? SelectedNav { get; set; }

    public ViewModelBase? CurrentPage => SelectedNav?.Page;

    partial void OnSelectedNavChanged(NavItem? value)
    {
        // The library can change on disk at any time (rips finish, files are moved), so read it on each visit.
        if (value?.Page is LibraryViewModel library) _ = library.RefreshCommand.ExecuteAsync(null);
        if (value?.Page is RipViewModel rip) rip.Discs.FollowDrive();
    }

    public string DrivesSummary => Session.DrivesSummary;

    [ObservableProperty] public partial string ToolsSummary { get; set; } = "Checking tools…";
    [ObservableProperty] public partial string ToolsHealth { get; set; } = string.Empty;
    [ObservableProperty] public partial string? DriveScanProblem { get; set; }

    /// <summary>Null until the tools have been looked for.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsAttention), nameof(StatusLabel))]
    public partial bool? ToolsMissing { get; set; }
    [ObservableProperty] public partial string MakeMkvKeyText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsAttention), nameof(StatusLabel))]
    public partial bool MakeMkvKeyFound { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsAttention), nameof(StatusLabel))]
    public partial bool IsCheckingKeys { get; set; }

    /// <summary>The dot at the foot of the rail: green while everything REWIND needs is there. Its details open on a click.</summary>
    public bool NeedsAttention => DriveScanProblem is not null || ToolsMissing == true || (ToolsMissing is not null && !IsCheckingKeys && !MakeMkvKeyFound);

    public string StatusLabel => NeedsAttention ? "Check" : ToolsMissing is null || (IsCheckingKeys && !MakeMkvKeyFound) ? "Starting" : "Ready";

    partial void OnDriveScanProblemChanged(string? value)
    {
        OnPropertyChanged(nameof(NeedsAttention));
        OnPropertyChanged(nameof(StatusLabel));
    }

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
        _ = _updatesPage.CheckIfDueAsync();
    }

    /// <summary>
    /// Refreshes the MakeMKV beta key and KEYDB.cfg in the background (see <see cref="KeySetup"/>),
    /// so ripping needs no manual key steps.
    /// </summary>
    private async Task UpdateKeysAsync(bool force)
    {
        IsCheckingKeys = true;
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
        IsCheckingKeys = false;
        _settingsPage.RefreshKeyDetails();
        _updatesPage.RefreshKeys();
        _settingsPage.Message = KeyStatus;
    }

    /// <summary>Rip on the Drives page opens the Rip page on that drive's disc.</summary>
    private void OpenFromDrives(string key)
    {
        if (key == "rip") _ripPage.Discs.ShowSelectedDrive();
        Navigate(key);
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
        // HandBrakeCLI only makes the smaller copies: while lossless rips are chosen, it is not "missing".
        var encodes = _services.Settings.RipOutput != Rewind.Core.Transcode.RipOutput.Lossless;
        all.AddRange(probes.Select(t => t.Name == "HandBrakeCLI" && !encodes ? t with { NotNeededYet = true } : t));
        ToolsSummary = string.Join(Environment.NewLine, all.Select(t => t.Summary));
        var missing = all.Where(t => t.IsMissing).Select(t => t.Name).ToList();
        ToolsMissing = missing.Count > 0;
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
