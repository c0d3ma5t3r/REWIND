using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rewind.Core.Ripping;

namespace Rewind.App.ViewModels;

/// <summary>
/// One line of the disc list: a drive, or a disc that was read, with its state. The same row is kept while
/// a disc goes from reading to review to saved, so what is typed for it stays put.
/// </summary>
public sealed partial class DiscRowViewModel(string key, Action<DiscRowViewModel> pick) : ObservableObject
{
    /// <summary>"drive:/dev/sr0", or the rip's id.</summary>
    public string Key { get; } = key;

    /// <summary>"Disc 5" inside its box set, otherwise the disc's label.</summary>
    [ObservableProperty] public partial string Name { get; private set; } = string.Empty;

    /// <summary>The whole disc label, or the drive's name and place.</summary>
    [ObservableProperty] public partial string FullName { get; private set; } = string.Empty;

    /// <summary>What the disc holds ("S02E04–S02E08"), or what the drive is doing.</summary>
    [ObservableProperty] public partial string Subline { get; private set; } = string.Empty;

    [ObservableProperty] public partial string State { get; private set; } = string.Empty;
    [ObservableProperty] public partial string? Detail { get; private set; }
    [ObservableProperty] public partial string? When { get; private set; }

    [ObservableProperty] public partial double Percent { get; private set; }
    [ObservableProperty] public partial bool ShowBar { get; private set; }
    [ObservableProperty] public partial bool IsSaved { get; private set; }
    [ObservableProperty] public partial bool IsProblem { get; private set; }
    [ObservableProperty] public partial bool IsSelected { get; set; }

    /// <summary>The drive, for a drive's row.</summary>
    [ObservableProperty] public partial DriveCardViewModel? Drive { get; private set; }

    /// <summary>The rip, while REWIND has it in memory (not for discs from an earlier run).</summary>
    [ObservableProperty] public partial RipJobViewModel? Job { get; private set; }

    /// <summary>Set while the disc's names wait to be checked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsReview))]
    public partial ReviewItemViewModel? Review { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEpisodes))]
    public partial IReadOnlyList<ProgressEpisode> Episodes { get; private set; } = [];

    [ObservableProperty] public partial string EpisodesHeading { get; private set; } = string.Empty;

    /// <summary>Where a saved disc's files are, for Open folder.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolder))]
    public partial string? Folder { get; private set; }

    /// <summary>Its names wait for a look, and not for the subtitle check (unless that was asked for, while looking).</summary>
    public bool NeedsReview => Review is { IsChecking: false } or { IsRechecking: true };
    public bool HasEpisodes => Episodes.Count > 0;
    public bool HasFolder => Folder is not null;
    public bool IsActive => Job?.IsActive == true;

    /// <summary>Stopped or failed with its read files kept: Resume and Delete files are offered.</summary>
    public bool CanResume => Job?.CanResume == true;

    /// <summary>An empty drive, or a blank disc, is drawn without colors.</summary>
    [ObservableProperty] public partial bool IsBlank { get; private set; }

    [RelayCommand]
    private void Pick() => pick(this);

    public void ShowDrive(DriveCardViewModel card)
    {
        Drive = card;
        Name = card.Headline;
        FullName = $"{card.Name} · {card.Place}";
        Subline = card.ScanError is not null ? "Could not read this disc"
            : card.IsScanning ? "Looking at the disc…"
            : card.QueueStatus ?? card.Subline;
        State = card.BusLabel;
        IsProblem = card.ScanError is not null;
        IsBlank = card.IsBlankOrEmpty;
        Percent = card.QueuePercent;
        ShowBar = card.IsRipping;
    }

    public void ShowDisc(DiscProgress disc, RipJobViewModel? job, ReviewItemViewModel? review, Func<string, string?> folderOf)
    {
        Name = SessionProgress.DiscNumberOf(disc.Disc) is { } n ? $"Disc {n}" : disc.Disc;
        FullName = disc.Disc;
        Subline = disc.Covers;
        When = disc.At.LocalDateTime.ToString("MMM d, HH:mm", System.Globalization.CultureInfo.CurrentCulture);
        Job = job;
        Review = review;
        OnPropertyChanged(nameof(NeedsReview));
        if (!Episodes.SequenceEqual(disc.Episodes ?? [])) Episodes = disc.Episodes ?? [];
        // A rip that was under way in an earlier run and could not be carried on.
        var lost = job is null && review is null
                   && disc.State is DiscProgressState.Reading or DiscProgressState.WaitingForReview or DiscProgressState.Saving or DiscProgressState.Encoding;
        RefreshState(lost ? null : disc.State, disc.Detail);
        EpisodesHeading = IsSaved ? "Episodes" : "Expected episodes";
        if (IsSaved) Folder ??= folderOf(disc.JobId);
    }

    /// <summary>The state and progress alone, for a rip that reports a new percentage.</summary>
    public void RefreshState(DiscProgressState? saved, string? detail)
    {
        var state = Job is { } live ? SessionProgress.StateOf(live.Job).State : saved;
        if (Review is not null) state = DiscProgressState.WaitingForReview;
        var job = Job?.Job;
        // While smaller copies are made, the bar covers all of the disc's copies.
        var encode = job?.Encode;
        Percent = state is DiscProgressState.Reading ? Job?.Percent ?? 0
            : encode is { } e ? Math.Round((e.Number - 1 + e.Fraction) / Math.Max(1, e.Total) * 100, 1)
            : Job?.WritePercent ?? 0;
        // A saved disc's detail is the damage the file checks found (see SessionProgress.StateOf).
        var damaged = state == DiscProgressState.Saved && (job is not null ? job.Damaged.Count > 0 : !string.IsNullOrEmpty(detail));
        ShowBar = Job is not null && (job!.State == RipJobState.Ripping || state is DiscProgressState.Saving or DiscProgressState.Encoding);
        State = state switch
        {
            DiscProgressState.Reading => job?.State == RipJobState.Queued ? "Waiting" : $"Reading {Percent:0}%",
            DiscProgressState.WaitingForReview => Review?.IsChecking == true ? "Checking subtitles" : "Check names",
            DiscProgressState.Saving => "Saving",
            DiscProgressState.Encoding => encode is { } c ? $"Encoding {c.Number} of {c.Total}" : "Waiting to encode",
            DiscProgressState.Saved when damaged => "Saved · skips",
            DiscProgressState.Saved => "Saved",
            DiscProgressState.Failed => "Failed",
            DiscProgressState.Cancelled => job?.Step == "Discarded" || detail == "Discarded" ? "Discarded" : CanResume ? "Stopped" : "Cancelled",
            _ => "Interrupted",
        };
        IsSaved = state == DiscProgressState.Saved;
        IsProblem = state is DiscProgressState.Failed or null || damaged;
        Detail = Job is { Detail.Length: > 0 } j ? j.Detail
            : state is null ? "REWIND closed before this disc was done. Insert it again to rip it."
            : detail;
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(CanResume));
    }
}

/// <summary>One box set in the disc list (discs whose labels differ only in the disc number), which folds open.</summary>
public sealed partial class DiscGroupViewModel(string name) : ObservableObject
{
    public string Name { get; } = name;

    /// <summary>Newest first.</summary>
    public ObservableCollection<DiscRowViewModel> Rows { get; } = new();

    [ObservableProperty] public partial bool IsExpanded { get; set; }

    /// <summary>"12 of 27 saved", counting episodes when the set has them and discs otherwise.</summary>
    [ObservableProperty] public partial string Summary { get; set; } = string.Empty;
}
