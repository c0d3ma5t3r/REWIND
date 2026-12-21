using Rewind.Core.Discs;
using Rewind.Core.Ripping;

namespace Rewind.Core.Tests;

public class BatchPlannerTests
{
    private static TitleInfo T(int id, int minutes) => new(id, null, TimeSpan.FromMinutes(minutes), minutes * 100L, 0, null, null, []);

    private static readonly DiscInfo Disc = new(DiscType.BluRay, null, "SAMPLE_FEATURE", [T(0, 5), T(1, 112), T(2, 25)]);

    [Fact]
    public void Main_feature_only_saves_the_longest_title_as_the_movie()
    {
        var job = BatchPlanner.Plan("/dev/sr0", Disc, "/lib/Movies", BatchTitles.MainFeature, TimeSpan.FromMinutes(10))!;

        var title = Assert.Single(job.Titles);
        Assert.Equal(1, title.Title.Id);
        Assert.Equal(Path.Combine("/lib/Movies", "Sample Feature", "Sample Feature.mkv"), title.TargetPath);
        Assert.True(job.Automatic);
    }

    [Fact]
    public void Extras_mode_adds_titles_over_the_minimum_length()
    {
        var job = BatchPlanner.Plan("/dev/sr0", Disc, "/lib/Movies", BatchTitles.MainFeatureAndExtras, TimeSpan.FromMinutes(10))!;

        Assert.Equal([1, 2], job.Titles.Select(t => t.Title.Id).Order());
        Assert.Contains(job.Titles, t => t.TargetPath.Contains("extras", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_disc_with_no_titles_gives_no_job()
    {
        Assert.Null(BatchPlanner.Plan("/dev/sr0", new DiscInfo(DiscType.Dvd, null, null, []), "/lib", BatchTitles.MainFeature, TimeSpan.Zero));
    }
}
