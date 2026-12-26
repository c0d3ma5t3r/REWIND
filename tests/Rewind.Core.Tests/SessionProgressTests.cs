using Rewind.Core.Discs;
using Rewind.Core.Ripping;

namespace Rewind.Core.Tests;

public class SessionProgressTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rewind-progress-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static TitleInfo T(int id) => new(id, null, TimeSpan.FromMinutes(44), 100, 0, null, null, []);

    [Fact]
    public void A_box_set_disc_is_listed_under_its_show_with_its_episodes_and_kept_across_restarts()
    {
        var root = Path.Combine(_dir, "Shows");
        var show = Path.Combine(root, "Doctor Who (2005)", "Season 01");
        var job = new RipJob("/dev/sr0", "DOCTOR_WHO_S1_D1", root,
        [
            new PlannedTitle(T(1), Path.Combine(show, "RoseS01E01.mkv"))
            {
                EpisodeNames = new Dictionary<string, string> { [Path.Combine(show, "RoseS01E01.mkv")] = "Rose" },
            },
            new PlannedTitle(T(2), Path.Combine(show, "The End of the WorldS01E02.mkv")),
            new PlannedTitle(T(3), Path.Combine(show, "The Unquiet DeadS01E03.mkv")),
        ]);
        var path = Path.Combine(_dir, "progress.json");
        var progress = new SessionProgress(path);

        progress.Update(job);
        var listed = Assert.Single(new SessionProgress(path).All);
        Assert.Equal("DOCTOR_WHO_S1", listed.Group);
        Assert.Equal("S01E01–S01E03", listed.Covers);
        Assert.Equal(DiscProgressState.Reading, listed.State);
        Assert.Equal(new ProgressEpisode("S01E01", "Rose"), listed.Episodes![0]);
        Assert.Equal(["S01E01", "S01E02", "S01E03"], listed.Episodes.Select(e => e.Code));

        progress.Clear();
        Assert.Single(progress.All); // still reading: not cleared
        progress.Clear(isLive: id => id == job.Id);
        Assert.Single(progress.All);
        progress.Clear(isLive: _ => false); // interrupted for good
        Assert.Empty(progress.All);
    }

    [Fact]
    public void Episodes_confirmed_by_subtitles_stay_confirmed_once_saved_under_those_numbers()
    {
        var root = Path.Combine(_dir, "Shows");
        var show = Path.Combine(root, "Doctor Who (2005)", "Season 01");
        var job = new RipJob("/dev/sr0", "DOCTOR_WHO_S1_D1", root, [new PlannedTitle(T(1), ""), new PlannedTitle(T(2), "")]);
        var path = Path.Combine(_dir, "progress.json");
        var progress = new SessionProgress(path);
        progress.Update(job, "S01E01–S01E02",
            [new("S01E01", "Rose") { Confirmed = true }, new("S01E02", "The End of the World") { Confirmed = true }]);

        // The names are approved, with the second episode changed by hand.
        job.Replan(root,
        [
            new PlannedTitle(T(1), Path.Combine(show, "RoseS01E01.mkv")),
            new PlannedTitle(T(2), Path.Combine(show, "The Unquiet DeadS01E03.mkv")),
        ]);
        progress.Update(job);

        var episodes = Assert.Single(new SessionProgress(path).All).Episodes!;
        Assert.Equal([("S01E01", true), ("S01E03", false)], episodes.Select(e => (e.Code, e.Confirmed)));
    }

    [Fact]
    public void A_movie_goes_under_movies()
    {
        var root = Path.Combine(_dir, "Movies");
        var job = new RipJob("/dev/sr0", "INCEPTION", root, [new PlannedTitle(T(0), Path.Combine(root, "Inception (2010)", "Inception (2010).mkv"))]);
        Assert.Equal("INCEPTION", SessionProgress.SetOf(job.DiscName));
        Assert.Equal("Inception (2010)", SessionProgress.CoversOf(job));
    }

    [Theory]
    [InlineData("DR_WHO_COMPLETE_SERIES_2018_D1", 1)]
    [InlineData("DR_WHO_COMPLETE_SERIES_2018_D12", 12)]
    [InlineData("FRIENDS_S1_DISC_02", 2)]
    [InlineData("Friends Season 1 Disc 3", 3)]
    [InlineData("INCEPTION", null)]
    [InlineData("BLADE_RUNNER_2049", null)]
    [InlineData("D2", null)]
    public void The_disc_number_comes_from_the_end_of_the_label(string label, int? number) =>
        Assert.Equal(number, SessionProgress.DiscNumberOf(label));

    [Theory]
    [InlineData("DR_WHO_COMPLETE_SERIES_2018_D1", "DR_WHO_COMPLETE_SERIES_2018")]
    [InlineData("DR_WHO_COMPLETE_SERIES_2018_D12", "DR_WHO_COMPLETE_SERIES_2018")]
    [InlineData("FRIENDS_S1_DISC_2", "FRIENDS_S1")]
    [InlineData("Friends Season 1 Disc 3", "Friends Season 1")]
    [InlineData("INCEPTION", "INCEPTION")]
    [InlineData("D2", "D2")]
    public void Discs_of_one_box_set_share_a_group(string label, string set) =>
        Assert.Equal(set, SessionProgress.SetOf(label));
}
