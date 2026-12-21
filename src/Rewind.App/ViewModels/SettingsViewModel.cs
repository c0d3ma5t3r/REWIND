using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewind.App.Services;
using Rewind.Core.Ripping;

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
    [ObservableProperty] public partial string MakeMkvConPath { get; set; } = string.Empty;
    [ObservableProperty] public partial string MpvPath { get; set; } = string.Empty;
    [ObservableProperty] public partial bool AutoUpdateBetaKey { get; set; }
    [ObservableProperty] public partial bool AutoUpdateKeyDb { get; set; }
    [ObservableProperty] public partial string KeyDbLanguage { get; set; } = "eng";
    [ObservableProperty] public partial string? Message { get; set; }

    public string SettingsPath => _services.SettingsStore.Path;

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
    private void Save()
    {
        if (!TryInt(MinTitleMinutes, 0, 600, out var minMinutes) || !TryInt(MakeMkvMinLengthSeconds, 0, 36000, out var minSeconds))
        {
            Message = "Lengths must be whole numbers.";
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
        s.MakeMkvConPath = MakeMkvConPath.Trim();
        s.MpvPath = MpvPath.Trim();
        s.AutoUpdateBetaKey = AutoUpdateBetaKey;
        s.AutoUpdateKeyDb = AutoUpdateKeyDb;
        s.KeyDbLanguage = ParseLanguages(KeyDbLanguage).FirstOrDefault() ?? "eng";
        try
        {
            _services.SaveSettings();
            Message = "Saved.";
            Saved?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message = $"Could not save settings: {ex.Message}";
        }
    }

    [RelayCommand]
    private void UpdateKeysNow()
    {
        Message = "Updating the beta key and KEYDB.cfg…";
        KeysUpdateRequested?.Invoke();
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
        MakeMkvConPath = s.MakeMkvConPath;
        MpvPath = s.MpvPath;
        AutoUpdateBetaKey = s.AutoUpdateBetaKey;
        AutoUpdateKeyDb = s.AutoUpdateKeyDb;
        KeyDbLanguage = s.KeyDbLanguage;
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
