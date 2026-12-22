using Rewind.Core.Discs;
using Rewind.Core.Naming;

namespace Rewind.Core.Ripping;

/// <summary>Which titles a batch rip saves from each disc.</summary>
public enum BatchTitles
{
    /// <summary>The longest title only.</summary>
    MainFeature,

    /// <summary>The main feature, plus every other title at least the minimum length, as extras.</summary>
    MainFeatureAndExtras,
}

/// <summary>
/// Plans a rip with no questions asked, for discs ripped one after another in batch mode. Each disc is
/// saved as a movie named from its disc name, so it can be renamed later in the media server.
/// </summary>
public static class BatchPlanner
{
    public static RipJob? Plan(string device, DiscInfo disc, string moviesRoot, BatchTitles titles, TimeSpan minLength,
        Transcode.RipOutput output = Transcode.RipOutput.Lossless, string? losslessRoot = null)
    {
        if (disc.MainFeature is not { } main) return null;
        var chosen = titles == BatchTitles.MainFeature
            ? [main]
            : disc.Titles.Where(t => t.Id == main.Id || t.Duration >= minLength).ToList();

        var name = JellyfinNamer.TitleFromLabel(disc.Name ?? disc.VolumeLabel);
        if (string.IsNullOrWhiteSpace(name)) name = disc.DisplayName;

        var plan = RipPlanner.Plan(new RipRequest
        {
            Kind = LibraryKind.Movie,
            Titles = chosen,
            Root = moviesRoot,
            MainTitleId = main.Id,
            Movie = new MovieName(name),
            Output = output,
            LosslessRoot = losslessRoot,
            Source = disc.Type,
        });
        return new RipJob(device, disc.DisplayName, moviesRoot, plan) { Automatic = true };
    }
}
