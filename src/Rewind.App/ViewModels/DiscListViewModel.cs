using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewind.App.Services;
using Rewind.Core.Drives;
using Rewind.Core.Processes;
using Rewind.Core.Ripping;

namespace Rewind.App.ViewModels;

/// <summary>
/// The Rip screen's list: the drives, then every disc of the session by box set, each with its state, and
/// the one shown beside it. It joins what the drives, the rip queue, the review list and the saved progress
/// each know about a disc.
/// </summary>
public sealed partial class DiscListViewModel : ViewModelBase
{
    private const string OtherDiscs = "Other discs";

    private readonly AppServices _services;
    private readonly DiscSession _session;
    private readonly AutoRipViewModel _autoRip;
    private readonly Dictionary<string, DiscRowViewModel> _rows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DiscGroupViewModel> _groups = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RipJobViewModel> _jobs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DiscMedia> _media = new(StringComparer.Ordinal);

    /// <summary>The selected row was clicked (or asked for), so it stays selected while other discs change.</summary>
    private bool _picked;
    private bool _wasReview;

    public DiscListViewModel(AppServices services, DiscSession session, AutoRipViewModel autoRip)
    {
        _services = services;
        _session = session;
        _autoRip = autoRip;

        foreach (var job in services.RipQueue.Jobs) JobFor(job);
        services.RipQueue.JobChanged += job => Dispatcher.UIThread.Post(() => OnJobChanged(job));
        services.RipQueue.JobsCleared += cleared => Dispatcher.UIThread.Post(() =>
        {
            foreach (var job in cleared) _jobs.Remove(job.Id);
            Sync();
        });
        autoRip.Discs.Changed += () => Dispatcher.UIThread.Post(Sync);
        autoRip.Inbox.CollectionChanged += (_, _) => Sync();
        autoRip.ChecksChanged += Sync;
        autoRip.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(AutoRipViewModel.IsOn)) return;
            _picked = false;
            Sync();
        };
        session.Drives.CollectionChanged += (_, e) =>
        {
            foreach (var card in e.OldItems?.OfType<DriveCardViewModel>() ?? []) card.PropertyChanged -= OnDriveChanged;
            foreach (var card in e.NewItems?.OfType<DriveCardViewModel>() ?? []) card.PropertyChanged += OnDriveChanged;
            Sync();
        };
        foreach (var card in session.Drives) card.PropertyChanged += OnDriveChanged;
        Sync();
    }

    /// <summary>Drives; while auto-rip is on, a drive reading a disc is shown by that disc instead.</summary>
    public ObservableCollection<DiscRowViewModel> Drives { get; } = new();

    public ObservableCollection<DiscGroupViewModel> Groups { get; } = new();

    [ObservableProperty]
    public partial DiscRowViewModel? Selected { get; private set; }

    public bool HasNoDrives => _session.Drives.Count == 0;
    public bool HasFinished => _rows.Values.Any(r => r.Drive is null && r.Review is null && !r.IsActive && !r.CanResume);

    // What the right-hand side shows for the selected row.
    public bool ShowsForm => !_autoRip.IsOn && Selected?.Drive?.Disc is not null;
    public bool ShowsDrive => Selected?.Drive is not null && !ShowsForm;
    public bool ShowsReview => Selected?.Review is not null;
    public bool ShowsDisc => Selected is { Drive: null, Review: null };

    /// <summary>Opens a rip that was just started.</summary>
    public void ShowJob(RipJob job)
    {
        JobFor(job);
        Sync();
        if (_rows.GetValueOrDefault(job.Id) is { } row) Pick(row);
    }

    /// <summary>Opens the drive chosen on the Drives page, or the disc it is reading.</summary>
    public void ShowSelectedDrive()
    {
        if (_session.Selected is not { } card) return;
        if ((Drives.FirstOrDefault(r => r.Drive == card) ?? ReadingRow(card.Device)) is { } row) Pick(row);
    }

    /// <summary>
    /// The Drives page may have chosen another drive since. The form follows the session's drive, so the
    /// list must too, or it would name one disc and rip the other.
    /// </summary>
    public void FollowDrive()
    {
        if (Selected?.Drive is { } shown && shown != _session.Selected) ShowSelectedDrive();
    }

    private DiscRowViewModel? ReadingRow(string device) =>
        _rows.Values.FirstOrDefault(r => r.Job is { } j && j.Job.Device == device && IsReading(j.Job));

    private static bool IsReading(RipJob job) => job.State is RipJobState.Queued or RipJobState.Ripping;

    private void Pick(DiscRowViewModel row)
    {
        _picked = true;
        Select(row);
    }

    private void Select(DiscRowViewModel? row)
    {
        if (Selected != row)
        {
            if (Selected is not null) Selected.IsSelected = false;
            Selected = row;
            if (row is not null)
            {
                row.IsSelected = true;
                if (_groups.Values.FirstOrDefault(g => g.Rows.Contains(row)) is { } group) group.IsExpanded = true;
            }
        }
        // The titles and names beside the list are those of the session's drive.
        if (row?.Drive is { } card && _session.Selected != card) _session.Select(card);
        _wasReview = row?.NeedsReview == true;
        OnPropertyChanged(nameof(ShowsForm));
        OnPropertyChanged(nameof(ShowsDrive));
        OnPropertyChanged(nameof(ShowsReview));
        OnPropertyChanged(nameof(ShowsDisc));
        OnPropertyChanged(nameof(HasNoDrives));
        OnPropertyChanged(nameof(HasFinished));
    }

    private void OnDriveChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not nameof(DriveCardViewModel.IsSelected)) Sync();
    }

    private RipJobViewModel JobFor(RipJob job)
    {
        // The same id comes back when a held rip is restored; keep the newest.
        if (!_jobs.TryGetValue(job.Id, out var vm) || vm.Job != job)
            _jobs[job.Id] = vm = new RipJobViewModel(job, _services.RipQueue);
        return vm;
    }

    private void OnJobChanged(RipJob job)
    {
        var vm = JobFor(job);
        var was = vm.State;
        vm.Refresh();
        // A percentage alone only changes its own row.
        if (vm.State == was && _rows.TryGetValue(job.Id, out var row) && row.Job == vm) row.RefreshState(null, job.Error);
        else Sync();
    }

    /// <summary>Brings the list in line with the drives, rips, reviews and saved progress, keeping the rows that stay.</summary>
    private void Sync()
    {
        var auto = _autoRip.IsOn;
        var jobs = _jobs.Values.Select(j => j.Job).ToList();
        var keys = new HashSet<string>(StringComparer.Ordinal);

        var drives = new List<DiscRowViewModel>();
        DiscRowViewModel? inserted = null;
        foreach (var card in _session.Drives)
        {
            var media = card.Drive.Media;
            var isNew = media.IsVideoDisc && _media.TryGetValue(card.Device, out var before) && before != media;
            _media[card.Device] = media;
            if (auto && jobs.Any(j => j.Device == card.Device && IsReading(j))) continue;
            var row = Row("drive:" + card.Device);
            row.ShowDrive(card);
            drives.Add(row);
            if (isNew) inserted = row;
        }

        var listed = _autoRip.Discs.All;
        var known = listed.Select(d => d.JobId).ToHashSet(StringComparer.Ordinal);
        // Rips under way that the saved progress doesn't have, such as after it was cleared.
        var unlisted = jobs.Where(j => !known.Contains(j.Id) && (j.IsActive || j.IsHeld || j.CanResume)).Select(j => new DiscProgress(j.Id,
            SessionProgress.SetOf(j.DiscName), j.DiscName, SessionProgress.CoversOf(j) ?? "", SessionProgress.StateOf(j).State, j.Error,
            j.StartedAt ?? j.DiscDoneAt ?? DateTimeOffset.Now, SessionProgress.EpisodesOf(j)));

        var groups = new List<DiscGroupViewModel>();
        foreach (var set in listed.Concat(unlisted)
                     .GroupBy(d => SessionProgress.DiscNumberOf(d.Disc) is null ? OtherDiscs : SessionProgress.SetOf(d.Disc), StringComparer.OrdinalIgnoreCase)
                     .OrderByDescending(g => g.Max(d => d.At)))
        {
            var discs = set.OrderByDescending(d => d.At).ToList();
            var rows = new List<DiscRowViewModel>();
            foreach (var disc in discs)
            {
                var row = Row(disc.JobId);
                row.ShowDisc(disc, _jobs.GetValueOrDefault(disc.JobId), _autoRip.Inbox.FirstOrDefault(i => i.Job.Id == disc.JobId), _autoRip.FolderOf);
                rows.Add(row);
            }
            if (!_groups.TryGetValue(set.Key, out var group))
                // The newest set starts open; the others stay as they were left.
                _groups[set.Key] = group = new DiscGroupViewModel(set.Key) { IsExpanded = groups.Count == 0 };
            Match(group.Rows, rows);
            var episodes = rows.Sum(r => r.Episodes.Count);
            group.Summary = episodes > 0
                ? $"{rows.Where(r => r.IsSaved).Sum(r => r.Episodes.Count)} of {episodes} saved"
                : $"{rows.Count(r => r.IsSaved)} of {rows.Count} saved";
            groups.Add(group);
        }

        Match(Drives, drives);
        Match(Groups, groups);
        foreach (var gone in _rows.Keys.Where(k => !keys.Contains(k)).ToList()) _rows.Remove(gone);
        foreach (var gone in _groups.Where(g => !groups.Contains(g.Value)).Select(g => g.Key).ToList()) _groups.Remove(gone);
        Choose(auto, inserted);

        DiscRowViewModel Row(string key)
        {
            keys.Add(key);
            return _rows.TryGetValue(key, out var row) ? row : _rows[key] = new DiscRowViewModel(key, Pick);
        }
    }

    /// <summary>
    /// Keeps the row being looked at. Otherwise: with auto-rip the next names to check, then a disc being
    /// read; without it, the disc in the drive. A row picked by hand stays until it is gone or its names are saved.
    /// </summary>
    private void Choose(bool auto, DiscRowViewModel? inserted)
    {
        var current = Selected is { } s && _rows.GetValueOrDefault(s.Key) == s ? s : null;
        if (current is null || _wasReview && !current.NeedsReview) _picked = false;
        if (!auto && inserted is not null && current?.NeedsReview != true)
        {
            _picked = false;
            Select(inserted);
            return;
        }

        int Rank(DiscRowViewModel r) => r switch
        {
            { Drive: { } d } when !auto && d.Drive.Media.IsVideoDisc => 0,
            { NeedsReview: true } => 1,
            { IsActive: true } or { Review: not null } => 2,
            { Drive: not null } => 3,
            _ => 4,
        };
        // Reviews are taken oldest first, as they were read.
        var order = Drives.Concat(_autoRip.Inbox.Select(i => _rows.GetValueOrDefault(i.Job.Id)).OfType<DiscRowViewModel>())
            .Concat(Groups.SelectMany(g => g.Rows));
        var best = order.OrderBy(Rank).ThenBy(r => r.Drive is not null && r.Drive == _session.Selected ? 0 : 1).FirstOrDefault();
        Select(current is not null && (_picked || best is null || Rank(current) <= Rank(best)) ? current : best);
    }

    /// <summary>Makes a bound list equal to another, moving only what changed.</summary>
    private static void Match<T>(ObservableCollection<T> list, IReadOnlyList<T> wanted) where T : class
    {
        for (var i = list.Count - 1; i >= 0; i--)
            if (!wanted.Contains(list[i])) list.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
        {
            var at = list.IndexOf(wanted[i]);
            if (at < 0) list.Insert(i, wanted[i]);
            else if (at != i) list.Move(at, i);
        }
    }

    /// <summary>Gives up a rip that could be resumed: its read files go, and its disc is ripped again when it is next inserted.</summary>
    [RelayCommand]
    private void DeleteFiles()
    {
        if (Selected?.Job is not { CanResume: true, Job: var job }) return;
        _services.RipQueue.Discard(job);
        _autoRip.Forget(job);
        _autoRip.AddLog($"Deleted the unfinished files of {job.DiscName}.");
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (Selected?.Folder is not { } folder || _services.Runner.Resolve("xdg-open") is not { } open) return;
        try { _services.Runner.StartDetached(new ProcessSpec(open, folder)); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { _autoRip.AddLog($"Could not open {folder}: {ex.Message}"); }
    }
}
