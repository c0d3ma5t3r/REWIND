using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewind.App.Services;
using Rewind.Core.Keys;
using Rewind.Core.Ripping;
using Rewind.Core.Subtitles;

namespace Rewind.App.ViewModels;

public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly AppServices _services;
    private readonly IDialogService _dialogs;

    public SettingsViewModel(AppServices services, IDialogService dialogs)
    {
        _services = services;
        _dialogs = dialogs;
        Revert();
    }

    /// <summary>Raised after settings are saved, so other screens can pick up the changes.</summary>
    public event Action? Saved;

    /// <summary>Raised by "Update keys now".</summary>
    public event Action? KeysUpdateRequested;

    [ObservableProperty] public partial string MoviesRoot { get; set; } = string.Empty;
    [ObservableProperty] public partial string ShowsRoot { get; set; } = string.Empty;
    [ObservableProperty] public partial string MinTitleMinutes { get; set; } = string.Empty;
    [ObservableProperty] public partial string MakeMkvMinLengthSeconds { get; set; } = string.Empty;
    [ObservableProperty] public partial string PreferredLanguages { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IncludeCommentary { get; set; }

    /// <summary>Episode files named "RoseS01E01.mkv" (true) or Jellyfin's "Doctor Who S01E01 Rose.mkv" (false).</summary>
    [ObservableProperty] public partial bool EpisodeTitleFirst { get; set; } = true;
    [ObservableProperty] public partial bool SaveLossless { get; set; } = true;
    [ObservableProperty] public partial bool SaveSmaller { get; set; }
    [ObservableProperty] public partial bool SaveBoth { get; set; }
    [ObservableProperty] public partial string MoviesLosslessRoot { get; set; } = string.Empty;
    [ObservableProperty] public partial string ShowsLosslessRoot { get; set; } = string.Empty;
    [ObservableProperty] public partial string BlurayQuality { get; set; } = string.Empty;
    [ObservableProperty] public partial string DvdQuality { get; set; } = string.Empty;
    [ObservableProperty] public partial string EncodePreset { get; set; } = "slow";

    public IReadOnlyList<string> EncodePresets { get; } = ["medium", "slow", "slower"];

    /// <summary>Shown greyed in an empty lossless folder box: where the copies go if it stays empty.</summary>
    public string MoviesLosslessHint => Rewind.Core.Ripping.OutputPlan.DefaultLosslessRoot(MoviesRoot);

    public string ShowsLosslessHint => Rewind.Core.Ripping.OutputPlan.DefaultLosslessRoot(ShowsRoot);

    partial void OnMoviesRootChanged(string value) => OnPropertyChanged(nameof(MoviesLosslessHint));

    partial void OnShowsRootChanged(string value) => OnPropertyChanged(nameof(ShowsLosslessHint));

    [RelayCommand]
    private async Task PickMoviesLosslessRoot()
    {
        var p = await _dialogs.PickFolderAsync("Movies (lossless) folder", string.IsNullOrWhiteSpace(MoviesLosslessRoot) ? MoviesLosslessHint : MoviesLosslessRoot);
        if (p is not null) MoviesLosslessRoot = p;
    }

    [RelayCommand]
    private async Task PickShowsLosslessRoot()
    {
        var p = await _dialogs.PickFolderAsync("Shows (lossless) folder", string.IsNullOrWhiteSpace(ShowsLosslessRoot) ? ShowsLosslessHint : ShowsLosslessRoot);
        if (p is not null) ShowsLosslessRoot = p;
    }

    [ObservableProperty] public partial bool GpuRendering { get; set; }
    [ObservableProperty] public partial bool NotifyOnEject { get; set; } = true;

    // Takes effect at once, without Save: turning it off and leaving the page used to keep it on.
    partial void OnNotifyOnEjectChanged(bool value)
    {
        if (_services is null || _services.Settings.NotifyOnEject == value) return;
        _services.Settings.NotifyOnEject = value;
        try { _services.SaveSettings(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Message = $"Could not save settings: {ex.Message}"; }
        OnPropertyChanged(nameof(AdvancedSummary));
    }

    public string LogPath => Rewind.App.Services.LogFile.Path;
    [ObservableProperty] public partial string MakeMkvConPath { get; set; } = string.Empty;
    [ObservableProperty] public partial string MpvPath { get; set; } = string.Empty;
    [ObservableProperty] public partial bool AutoUpdateBetaKey { get; set; }
    [ObservableProperty] public partial bool AutoUpdateKeyDb { get; set; }
    [ObservableProperty] public partial string MaxParallelRips { get; set; } = string.Empty;
    [ObservableProperty] public partial string ScratchFolder { get; set; } = string.Empty;
    [ObservableProperty] public partial bool EjectWhenDone { get; set; }
    [ObservableProperty] public partial bool CheckFilesForDamage { get; set; }
    [ObservableProperty] public partial bool MakeMkvNoScan { get; set; }
    [ObservableProperty] public partial string MakeMkvCacheMegabytes { get; set; } = string.Empty;
    [ObservableProperty] public partial string? Message { get; set; }

    [ObservableProperty] public partial bool CheckEpisodeSubtitles { get; set; } = true;
    [ObservableProperty] public partial string SubtitlesApiKey { get; set; } = string.Empty;
    [ObservableProperty] public partial string SubtitlesUser { get; set; } = string.Empty;
    [ObservableProperty] public partial string SubtitlesPassword { get; set; } = string.Empty;
    [ObservableProperty] public partial string? SubtitlesTest { get; set; }

    public string SubtitlesSummary => !CheckEpisodeSubtitles ? "Off"
        : string.IsNullOrWhiteSpace(SubtitlesApiKey) ? "Needs an OpenSubtitles key" : "By subtitles";

    private void SaveAccount()
    {
        _services.Settings.CheckEpisodeSubtitles = CheckEpisodeSubtitles;
        _services.Account = new OpenSubtitlesAccount(SubtitlesApiKey.Trim(), SubtitlesUser.Trim(), SubtitlesPassword);
        _services.Account.Save();
    }

    /// <summary>Saves this section alone and asks OpenSubtitles whether the key and login work.</summary>
    [RelayCommand]
    private async Task TestSubtitles()
    {
        SubtitlesTest = "Asking OpenSubtitles…";
        try
        {
            SaveAccount();
            _services.SaveSettings();
            SubtitlesTest = await _services.OpenSubtitles.TestAsync(_services.Closing);
        }
        catch (SubtitleSourceException ex) { SubtitlesTest = ex.Message; }
        catch (OperationCanceledException) { SubtitlesTest = null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SubtitlesTest = $"Could not save settings: {ex.Message}"; }
    }

    [RelayCommand]
    private void OpenKeyPage()
    {
        if (_services.Runner.Resolve("xdg-open") is not { } open) return;
        try { _services.Runner.StartDetached(new Rewind.Core.Processes.ProcessSpec(open, OpenSubtitlesClient.KeyUrl)); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { SubtitlesTest = $"Open {OpenSubtitlesClient.KeyUrl} in a browser."; }
    }

    /// <summary>What is set in each section now, under its name in the menu.</summary>
    public string FoldersSummary => $"{MoviesRoot}, {ShowsRoot}";

    public string QualitySummary => SaveLossless ? "Lossless" : $"{(SaveBoth ? "Lossless and smaller" : "Smaller")}, RF {BlurayQuality}, {EncodePreset}";

    public string TracksSummary => $"{(ParseLanguages(PreferredLanguages) is { Count: > 0 } l ? string.Join(", ", l) : "All languages")}, {(IncludeCommentary ? "with" : "no")} commentary";

    public string DrivesSummary => $"{(MaxParallelRips.Trim() is "" or "0" ? "One disc per drive" : $"{MaxParallelRips} at once")}, {(EjectWhenDone ? "eject when done" : "no eject")}";

    public string KeysSummary => (AutoUpdateBetaKey, AutoUpdateKeyDb) switch
    {
        (true, true) => "Kept current every day",
        (false, false) => "Updated by hand",
        (true, false) => "MakeMKV key kept current",
        _ => "KEYDB.cfg kept current",
    };

    public string AdvancedSummary => $"{(string.IsNullOrWhiteSpace(MakeMkvConPath) && string.IsNullOrWhiteSpace(MpvPath) ? "Built-in tools" : "Own tools")}, notifications {(NotifyOnEject ? "on" : "off")}";

    private static readonly string[] Summaries =
        [nameof(FoldersSummary), nameof(QualitySummary), nameof(TracksSummary), nameof(SubtitlesSummary), nameof(DrivesSummary), nameof(KeysSummary), nameof(AdvancedSummary)];

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(Message) || Summaries.Contains(e.PropertyName)) return;
        foreach (var summary in Summaries) base.OnPropertyChanged(new PropertyChangedEventArgs(summary));
    }

    public string SettingsPath => _services.SettingsStore.Path;

    /// <summary>The installed KEYDB.cfg's SHA-256, entries and dates, refreshed after each key update.</summary>
    public string KeyDbDetails
    {
        get
        {
            var s = _services.Settings;
            var db = KeyFiles.ReadKeyDb(KeyFiles.MakeMkvKeyDb);
            if (!db.Exists) return "KEYDB.cfg: not installed yet.";
            var sha = KeyDbUpdater.Sha256OfFile(db.Path);
            var changed = s.KeyDbChangedUtc is { } c ? $"changed {c.ToLocalTime():MMM d, h:mm tt}" : "changed: unknown";
            var checkedAt = s.LastKeyDbCheckUtc is { } k ? $"checked {k.ToLocalTime():MMM d, h:mm tt}" : "not checked yet";
            return $"English KEYDB.cfg · {db.Entries:N0} discs · {changed} · {checkedAt}\nSHA-256 {sha}";
        }
    }

    public void RefreshKeyDetails() => OnPropertyChanged(nameof(KeyDbDetails));

    /// <summary>The MakeMKV selection rule for these preferences, to paste into MakeMKV's preferences.</summary>
    public string SelectionRule => TrackPreferences.ToMakeMkvSelectionRule(ParseLanguages(PreferredLanguages), IncludeCommentary);

    partial void OnPreferredLanguagesChanged(string value) => OnPropertyChanged(nameof(SelectionRule));

    partial void OnIncludeCommentaryChanged(bool value) => OnPropertyChanged(nameof(SelectionRule));

    [RelayCommand]
    private async Task PickMoviesRoot()
    {
        var p = await _dialogs.PickFolderAsync("Movies folder", MoviesRoot);
        if (p is not null) MoviesRoot = p;
    }

    [RelayCommand]
    private async Task PickShowsRoot()
    {
        var p = await _dialogs.PickFolderAsync("Shows folder", ShowsRoot);
        if (p is not null) ShowsRoot = p;
    }

    [RelayCommand]
    private async Task PickScratchFolder()
    {
        var p = await _dialogs.PickFolderAsync("Scratch folder", string.IsNullOrWhiteSpace(ScratchFolder) ? null : ScratchFolder);
        if (p is not null) ScratchFolder = p;
    }

    [RelayCommand]
    private void Save()
    {
        if (!TryInt(MinTitleMinutes, 0, 600, out var minMinutes) || !TryInt(MakeMkvMinLengthSeconds, 0, 36000, out var minSeconds))
        {
            Message = "Lengths must be whole numbers.";
            return;
        }
        if (!TryInt(MaxParallelRips, 0, 16, out var maxParallel))
        {
            Message = "Discs at once must be a whole number from 0 (one per drive) to 16.";
            return;
        }
        if (!TryInt(string.IsNullOrWhiteSpace(MakeMkvCacheMegabytes) ? "0" : MakeMkvCacheMegabytes, 0, 8192, out var cacheMb))
        {
            Message = "The read buffer must be a whole number of MB from 0 (MakeMKV's default) to 8192.";
            return;
        }
        if (!TryInt(BlurayQuality, 10, 35, out var bdQuality) || !TryInt(DvdQuality, 10, 35, out var dvdQuality))
        {
            Message = "Quality must be a whole number from 10 to 35 (lower is better and bigger; 20 to 22 is a good range).";
            return;
        }
        if (string.IsNullOrWhiteSpace(MoviesRoot) || string.IsNullOrWhiteSpace(ShowsRoot))
        {
            Message = "Choose a Movies folder and a Shows folder.";
            return;
        }

        var s = _services.Settings;
        s.MoviesRoot = MoviesRoot.Trim();
        s.ShowsRoot = ShowsRoot.Trim();
        s.MinTitleMinutes = minMinutes;
        s.MakeMkvMinLengthSeconds = minSeconds;
        s.PreferredLanguages = ParseLanguages(PreferredLanguages);
        s.IncludeCommentary = IncludeCommentary;
        s.GpuRendering = GpuRendering;
        s.NotifyOnEject = NotifyOnEject;
        s.EpisodeStyle = EpisodeTitleFirst ? Rewind.Core.Naming.EpisodeFileStyle.TitleThenCode : Rewind.Core.Naming.EpisodeFileStyle.SeriesCodeTitle;
        s.RipOutput = SaveBoth ? Rewind.Core.Transcode.RipOutput.Both
            : SaveSmaller ? Rewind.Core.Transcode.RipOutput.Smaller : Rewind.Core.Transcode.RipOutput.Lossless;
        s.MoviesLosslessRoot = MoviesLosslessRoot.Trim();
        s.ShowsLosslessRoot = ShowsLosslessRoot.Trim();
        s.BlurayQuality = bdQuality;
        s.DvdQuality = dvdQuality;
        s.EncodePreset = EncodePresets.Contains(EncodePreset) ? EncodePreset : "slow";
        s.MakeMkvConPath = MakeMkvConPath.Trim();
        s.MpvPath = MpvPath.Trim();
        s.AutoUpdateBetaKey = AutoUpdateBetaKey;
        s.AutoUpdateKeyDb = AutoUpdateKeyDb;
        s.MaxParallelRips = maxParallel;
        s.ScratchFolder = ScratchFolder.Trim();
        s.EjectWhenDone = EjectWhenDone;
        s.CheckFilesForDamage = CheckFilesForDamage;
        s.MakeMkvNoScan = MakeMkvNoScan;
        s.MakeMkvCacheMegabytes = cacheMb;
        try
        {
            SaveAccount();
            _services.SaveSettings();
            Message = "Saved.";
            Saved?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message = $"Could not save settings: {ex.Message}";
        }
    }

    /// <summary>Shown for the AppImage and published builds, not under dotnet run.</summary>
    public bool CanAddToMenu => DesktopIntegration.IsAvailable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MenuButtonText))]
    public partial bool IsInMenu { get; set; } = DesktopIntegration.IsInstalled;

    public string MenuButtonText => IsInMenu ? "Remove from app menu" : "Add to app menu";

    [RelayCommand]
    private void ToggleMenuEntry()
    {
        try
        {
            Message = IsInMenu ? DesktopIntegration.RemoveNow() : DesktopIntegration.InstallNow();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Message = $"Could not change the app-menu entry: {ex.Message}";
        }
        IsInMenu = DesktopIntegration.IsInstalled;
    }

    [RelayCommand]
    private void UpdateKeysNow()
    {
        Message = "Updating the beta key and KEYDB.cfg…";
        KeysUpdateRequested?.Invoke();
    }

    /// <summary>The Rip screen changed the Movies or Shows folder: show it here, leaving other edits alone.</summary>
    public void ReloadFolders()
    {
        MoviesRoot = _services.Settings.MoviesRoot;
        ShowsRoot = _services.Settings.ShowsRoot;
    }

    /// <summary>The auto-rip panel changed what a rip saves: show it here, leaving other edits alone.</summary>
    public void ReloadOutput()
    {
        var s = _services.Settings;
        SaveLossless = s.RipOutput == Rewind.Core.Transcode.RipOutput.Lossless;
        SaveSmaller = s.RipOutput == Rewind.Core.Transcode.RipOutput.Smaller;
        SaveBoth = s.RipOutput == Rewind.Core.Transcode.RipOutput.Both;
    }

    [RelayCommand]
    private void Revert()
    {
        var s = _services.Settings;
        MoviesRoot = s.MoviesRoot;
        ShowsRoot = s.ShowsRoot;
        MinTitleMinutes = s.MinTitleMinutes.ToString(CultureInfo.InvariantCulture);
        MakeMkvMinLengthSeconds = s.MakeMkvMinLengthSeconds.ToString(CultureInfo.InvariantCulture);
        PreferredLanguages = string.Join(", ", s.PreferredLanguages);
        IncludeCommentary = s.IncludeCommentary;
        GpuRendering = s.GpuRendering;
        NotifyOnEject = s.NotifyOnEject;
        EpisodeTitleFirst = s.EpisodeStyle == Rewind.Core.Naming.EpisodeFileStyle.TitleThenCode;
        SaveLossless = s.RipOutput == Rewind.Core.Transcode.RipOutput.Lossless;
        SaveSmaller = s.RipOutput == Rewind.Core.Transcode.RipOutput.Smaller;
        SaveBoth = s.RipOutput == Rewind.Core.Transcode.RipOutput.Both;
        MoviesLosslessRoot = s.MoviesLosslessRoot;
        ShowsLosslessRoot = s.ShowsLosslessRoot;
        BlurayQuality = s.BlurayQuality.ToString(CultureInfo.InvariantCulture);
        DvdQuality = s.DvdQuality.ToString(CultureInfo.InvariantCulture);
        EncodePreset = s.EncodePreset;
        MakeMkvConPath = s.MakeMkvConPath;
        MpvPath = s.MpvPath;
        AutoUpdateBetaKey = s.AutoUpdateBetaKey;
        AutoUpdateKeyDb = s.AutoUpdateKeyDb;
        MaxParallelRips = s.MaxParallelRips.ToString(CultureInfo.InvariantCulture);
        ScratchFolder = s.ScratchFolder;
        EjectWhenDone = s.EjectWhenDone;
        CheckFilesForDamage = s.CheckFilesForDamage;
        MakeMkvNoScan = s.MakeMkvNoScan;
        MakeMkvCacheMegabytes = s.MakeMkvCacheMegabytes.ToString(CultureInfo.InvariantCulture);
        CheckEpisodeSubtitles = s.CheckEpisodeSubtitles;
        SubtitlesApiKey = _services.Account.ApiKey;
        SubtitlesUser = _services.Account.UserName;
        SubtitlesPassword = _services.Account.Password;
        SubtitlesTest = null;
        Message = null;
    }

    internal static List<string> ParseLanguages(string text) =>
        text.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim().ToLowerInvariant())
            .Where(l => l.Length == 3 && l.All(char.IsAsciiLetterLower))
            .Distinct()
            .ToList();

    private static bool TryInt(string s, int min, int max, out int value) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
}
