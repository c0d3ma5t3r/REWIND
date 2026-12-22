using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewind.App.Services;
using Rewind.Core.Keys;
using Rewind.Core.Processes;
using Rewind.Core.Updates;

namespace Rewind.App.ViewModels;

/// <summary>One dependency on the Updates screen.</summary>
public sealed class DependencyRowViewModel(DependencyStatus status)
{
    public DependencyStatus Status { get; } = status;
    public string Name => Status.Name;
    public string Role => Status.Role;
    public string ProjectUrl => Status.ProjectUrl;
    public string Versions => Status.Latest is { } latest
        ? $"REWIND has {Status.Pinned} · latest {latest}"
        : $"REWIND has {Status.Pinned}";
    public string StateText => Status.Error is not null ? "Couldn't check" : Status.HasUpdate ? "Newer version" : "Up to date";
    public bool HasUpdate => Status.HasUpdate;
    public bool HasError => Status.Error is not null;
    public string? Error => Status.Error;

    /// <summary>The release notes of every version newer than REWIND's, newest first.</summary>
    public string Changelog
    {
        get
        {
            if (!Status.HasUpdate) return string.Empty;
            var sb = new StringBuilder();
            foreach (var r in Status.Newer)
            {
                sb.Append(Status.Name).Append(' ').Append(r.Version);
                if (r.Date is { } d) sb.Append("  ·  ").Append(d.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.CurrentCulture));
                sb.AppendLine();
                sb.AppendLine(string.IsNullOrWhiteSpace(r.Notes) ? $"Release notes: {r.Url}" : Trim(r.Notes!));
                sb.AppendLine();
            }
            return sb.ToString().TrimEnd();
        }
    }

    public string ChangelogHeader => Status.Newer.Count == 1
        ? $"What changed in {Status.Newer[0].Version}"
        : $"What changed in {Status.Newer.Count} newer releases";

    /// <summary>Release notes can be very long (mpv's are); keep the screen readable.</summary>
    private static string Trim(string notes)
    {
        var text = notes.ReplaceLineEndings("\n").Trim();
        return text.Length <= 4000 ? text : text[..4000] + "\n…";
    }
}

/// <summary>
/// The Updates screen: how the libraries and tools inside REWIND compare with their latest releases,
/// with what changed, and the state of the MakeMKV beta key and KEYDB.cfg. REWIND doesn't update
/// itself (it has no GitHub token, by choice): a newer dependency arrives with a newer REWIND release.
/// </summary>
public sealed partial class UpdatesViewModel : ViewModelBase
{
    private readonly AppServices _services;
    private readonly Func<Task> _updateKeys;
    private bool _checking;

    public UpdatesViewModel(AppServices services, Func<Task> updateKeys)
    {
        _services = services;
        _updateKeys = updateKeys;
        if (UpdateChecker.LoadCached() is { } cached) Show(cached);
        RefreshKeys();
    }

    /// <summary>Raised with the number of dependencies that have a newer release, for the menu badge.</summary>
    public event Action<int>? UpdateCountChanged;

    public ObservableCollection<DependencyRowViewModel> Dependencies { get; } = [];

    public int UpdateCount { get; private set; }

    [ObservableProperty] public partial string CheckedText { get; set; } = "Not checked yet.";
    [ObservableProperty] public partial string? Summary { get; set; }
    [ObservableProperty] public partial bool IsChecking { get; set; }
    [ObservableProperty] public partial string BetaKeyText { get; set; } = string.Empty;
    [ObservableProperty] public partial string BetaKeyCountdown { get; set; } = string.Empty;
    [ObservableProperty] public partial bool BetaKeyWarning { get; set; }
    [ObservableProperty] public partial string KeyDbText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsUpdatingKeys { get; set; }

    public string RewindVersion => $"REWIND {_services.Version}";

    public bool AutoCheck
    {
        get => _services.Settings.AutoCheckDependencyUpdates;
        set
        {
            if (_services.Settings.AutoCheckDependencyUpdates == value) return;
            _services.Settings.AutoCheckDependencyUpdates = value;
            Save();
            OnPropertyChanged();
        }
    }

    /// <summary>At start-up: check when the last check is more than a day old.</summary>
    public Task CheckIfDueAsync()
    {
        if (!AutoCheck) return Task.CompletedTask;
        var last = UpdateChecker.LoadCached()?.CheckedUtc;
        return last is { } l && DateTime.UtcNow - l < TimeSpan.FromHours(20) ? Task.CompletedTask : Check();
    }

    [RelayCommand]
    private async Task Check()
    {
        if (_checking) return;
        _checking = true;
        IsChecking = true;
        CheckedText = "Checking…";
        try
        {
            var report = await Task.Run(() => new UpdateChecker(_services.Http).CheckAsync());
            try { UpdateChecker.Save(report); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Show(report);
            foreach (var d in report.Dependencies.Where(d => d.HasUpdate))
                _services.Log.Add($"update: {d.Name} {d.Latest} is out (REWIND has {d.Pinned})");
        }
        finally
        {
            _checking = false;
            IsChecking = false;
        }
    }

    private void Show(UpdateReport report)
    {
        Dependencies.Clear();
        foreach (var d in report.Dependencies) Dependencies.Add(new DependencyRowViewModel(d));
        CheckedText = $"Checked {report.CheckedUtc.ToLocalTime().ToString("MMM d, h:mm tt", CultureInfo.CurrentCulture)}";
        var failed = report.Dependencies.Count(d => d.Error is not null);
        Summary = report.UpdateCount switch
        {
            0 when failed == 0 => "Everything REWIND is built with is the latest release.",
            0 => $"No newer releases found; {failed} couldn't be checked.",
            var n => $"{n} newer release{(n == 1 ? "" : "s")} since this REWIND was built. They arrive with the next REWIND release: download the new AppImage, or git pull and run ./install-appimage.sh.",
        };
        UpdateCount = report.UpdateCount;
        UpdateCountChanged?.Invoke(report.UpdateCount);
    }

    [RelayCommand]
    private async Task UpdateKeys()
    {
        IsUpdatingKeys = true;
        try { await _updateKeys(); }
        finally
        {
            IsUpdatingKeys = false;
            RefreshKeys();
        }
    }

    [RelayCommand]
    private void OpenLink(string? url)
    {
        if (string.IsNullOrEmpty(url) || _services.Runner.Resolve("xdg-open") is not { } open) return;
        try { _services.Runner.StartDetached(new ProcessSpec(open, url)); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    public void RefreshKeys()
    {
        var s = _services.Settings;
        var key = KeyFiles.ReadMakeMkvKey();
        var checkedAt = s.LastBetaKeyCheckUtc is { } c ? $"checked {c.ToLocalTime():MMM d, h:mm tt}" : "not checked yet";
        BetaKeyText = key.HasKey ? $"Installed in ~/.MakeMKV/settings.conf · {checkedAt}" : $"Not installed yet · {checkedAt}";

        var expiry = BetaKeyExpiry.Parse(s.BetaKeyValidUntil);
        if (key.HasKey && expiry is { } e)
        {
            var days = BetaKeyExpiry.DaysLeft(e, DateOnly.FromDateTime(DateTime.Now));
            BetaKeyCountdown = days switch
            {
                < 0 => $"Expired {e:MMM d, yyyy}. REWIND fetches the new key from the MakeMKV forum as soon as it's posted.",
                0 => "Expires today. The forum usually posts the next key before then.",
                _ => $"{days} day{(days == 1 ? "" : "s")} left (valid until {e:MMM d, yyyy}). REWIND fetches the next key by itself.",
            };
            BetaKeyWarning = days <= 14;
        }
        else
        {
            BetaKeyCountdown = s.BetaKeyValidUntil is { } t ? $"Valid until {t}." : "Expiry not known yet.";
            BetaKeyWarning = false;
        }

        var db = KeyFiles.ReadKeyDb(KeyFiles.MakeMkvKeyDb);
        var dbChecked = s.LastKeyDbCheckUtc is { } k ? $"checked {k.ToLocalTime():MMM d, h:mm tt}" : "not checked yet";
        KeyDbText = db.Exists
            ? $"English · {db.Entries:N0} discs · changed {(s.KeyDbChangedUtc ?? db.LastWriteUtc)?.ToLocalTime():MMM d, yyyy} · {dbChecked}\nSHA-256 {s.KeyDbSha256 ?? KeyDbUpdater.Sha256OfFile(db.Path)}"
            : $"Not installed yet · {dbChecked}";
    }

    private void Save()
    {
        try { _services.SaveSettings(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
