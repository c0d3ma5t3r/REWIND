using Rewind.Core.Ripping;

namespace Rewind.App.ViewModels;

/// <summary>One show (or Movies) in the session progress list, with its discs in the order they were read.</summary>
public sealed class ProgressGroupViewModel(string name, string? next, IReadOnlyList<ProgressDiscRow> discs)
{
    public string Name { get; } = name;

    /// <summary>"Next disc starts at S02E04", for the show auto-rip is numbering.</summary>
    public string? Next { get; } = next;

    public bool HasNext => Next is not null;
    public IReadOnlyList<ProgressDiscRow> Discs { get; } = discs;

    /// <summary>"4 of 6 discs saved".</summary>
    public string Summary => $"{Discs.Count(d => d.IsSaved)} of {Discs.Count} disc{(Discs.Count == 1 ? "" : "s")} saved";
}

public sealed class ProgressDiscRow(DiscProgress disc)
{
    public string Disc { get; } = disc.Disc;
    public string Covers { get; } = disc.Covers;
    public string When { get; } = disc.At.LocalDateTime.ToString("MMM d, HH:mm", System.Globalization.CultureInfo.CurrentCulture);
    public bool IsSaved => disc.State == DiscProgressState.Saved;
    public bool IsProblem => disc.State is DiscProgressState.Failed;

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
