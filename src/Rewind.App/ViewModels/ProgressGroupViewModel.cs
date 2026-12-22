using CommunityToolkit.Mvvm.ComponentModel;
using Rewind.Core.Ripping;

namespace Rewind.App.ViewModels;

/// <summary>One box set in the progress list (discs whose labels differ only in the disc number), which folds open.</summary>
public sealed partial class ProgressGroupViewModel(string name, string? next, IReadOnlyList<ProgressDiscRow> discs) : ObservableObject
{
    public string Name { get; } = name;

    /// <summary>"next S02E04", for the show auto-rip is numbering.</summary>
    public string? Next { get; } = next;

    public bool HasNext => Next is not null;
    public IReadOnlyList<ProgressDiscRow> Discs { get; } = discs;

    [ObservableProperty] public partial bool IsExpanded { get; set; }

    /// <summary>"3 discs · 16 episodes · 2 saved".</summary>
    public string Summary
    {
        get
        {
            var episodes = Discs.Sum(d => d.Episodes.Count);
            var discsText = $"{Discs.Count} disc{(Discs.Count == 1 ? "" : "s")}";
            var saved = Discs.Count(d => d.IsSaved);
            return episodes > 0
                ? $"{discsText} · {episodes} episode{(episodes == 1 ? "" : "s")} · {saved} saved"
                : $"{discsText} · {saved} saved";
        }
    }
}

/// <summary>One disc of a set: its name and state, then its episodes one per line.</summary>
public sealed class ProgressDiscRow(DiscProgress disc)
{
    public string Disc { get; } = disc.Disc;
    public string Covers { get; } = disc.Covers;
    public string When { get; } = disc.At.LocalDateTime.ToString("MMM d, HH:mm", System.Globalization.CultureInfo.CurrentCulture);
    public bool IsSaved => disc.State == DiscProgressState.Saved;
    public bool IsProblem => disc.State is DiscProgressState.Failed;

    public IReadOnlyList<ProgressEpisodeRow> Episodes { get; } =
        (disc.Episodes ?? []).Select(e => new ProgressEpisodeRow(e.Code, e.Name ?? string.Empty)).ToList();

    public bool HasEpisodes => Episodes.Count > 0;

    public string State { get; } = disc.State switch
    {
        DiscProgressState.Reading => "Reading",
        DiscProgressState.WaitingForReview => "Waiting for review",
        DiscProgressState.Saving => "Saving",
        DiscProgressState.Encoding => "Encoding",
        DiscProgressState.Saved => "Saved",
        DiscProgressState.Failed => "Failed",
        _ => "Cancelled",
    };

    public string? Detail { get; } = disc.Detail;
}

public sealed record ProgressEpisodeRow(string Code, string Name);
