using Rewind.Core.Discs;
using Rewind.Core.Metadata;
using Rewind.Core.Naming;
using Rewind.Core.Ripping;

namespace Rewind.Core.Tests;

public class AutoRipTests
{
    private static DiscInfo TvSpan() =>
        Rewind.Core.Ripping.MakeMkv.MakeMkvInfoParser.Parse(FakeProcessRunner.Fixture("makemkv-info-dvd-tv-span.txt"));

    private static EpisodeGuide DoctorWho() =>
        new(TvMazeClient.ParseEpisodes(string.Join('\n', FakeProcessRunner.Fixture("tvmaze-doctor-who-episodes.json"))));

    private static AutoRipSettings Tv(string series, int season, int episode, EpisodeGuide? guide) =>
        new(LibraryKind.TvShow, "/lib/Movies", "/lib/Shows", Show: new BatchShow(new SeriesName(series, 2005), season, episode, guide));

    private static TitleInfo T(int id, double minutes, int chapters = 6) =>
        new(id, null, TimeSpan.FromMinutes(minutes), 1_000_000, chapters, null, null, []);

    [Fact]
    public void A_clear_tv_disc_is_saved_straight_away_when_allowed_and_moves_the_count_on()
    {
        var plan = AutoRipPlanner.Plan("/dev/sr0", TvSpan(), Tv("Doctor Who", 1, 13, DoctorWho()), EpisodeFileStyle.TitleThenCode, saveClearMatches: true);

        Assert.True(plan.Notes!.IsClear, string.Join(" | ", plan.Notes.Flags));
        Assert.False(plan.Job!.HoldForReview);
        Assert.Equal((2, 4), (plan.NextSeason, plan.NextEpisode));
        Assert.Contains(plan.Job.Titles, t => t.TargetPath.EndsWith("NewEarthS02E01.mkv", StringComparison.Ordinal));
    }

    [Fact]
    public void Episodes_past_what_tvmaze_lists_hold_the_disc()
    {
        var plan = AutoRipPlanner.Plan("/dev/sr0", TvSpan(), Tv("Doctor Who", 2, 20, DoctorWho()), EpisodeFileStyle.TitleThenCode, saveClearMatches: true);

        Assert.False(plan.Notes!.IsClear);
        Assert.True(plan.Job!.HoldForReview);
        Assert.Contains(plan.Notes.Flags, f => f.Contains("S02E20 isn't on TVmaze: season 2 has 13 episodes", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_auto_save_every_disc_is_held_with_its_suggestion()
    {
        var plan = AutoRipPlanner.Plan("/dev/sr0", TvSpan(), Tv("Doctor Who", 1, 13, DoctorWho()), EpisodeFileStyle.TitleThenCode, saveClearMatches: false);

        Assert.True(plan.Job!.HoldForReview);
        var notes = ReviewNotes.FromJson(plan.Job.ReviewData)!;
        Assert.Equal(["S01E13", "S00E02", "S02E01", "S02E02", "S02E03"], notes.Episodes.Select(e => e.Code));
        var replanned = RipPlanner.Plan(notes.ToRequest(plan.Job.Titles.Select(t => t.Title).ToList()));
        Assert.Equal(5, replanned.Count);
    }

    [Fact]
    public void A_label_from_another_series_holds_the_disc_and_keeps_the_count()
    {
        var plan = AutoRipPlanner.Plan("/dev/sr0", TvSpan(), Tv("Friends", 1, 13, null), EpisodeFileStyle.TitleThenCode, saveClearMatches: true);

        Assert.True(plan.Job!.HoldForReview);
        Assert.Contains(plan.Notes!.Flags, f => f.Contains("doesn't look like Friends"));
        Assert.Contains(plan.Notes.Flags, f => f.StartsWith("No TVmaze match"));
        Assert.Null(plan.NextEpisode);
    }

    [Fact]
    public void A_label_naming_another_season_holds_the_disc()
    {
        var plan = AutoRipPlanner.Plan("/dev/sr0", TvSpan(), Tv("Doctor Who", 3, 1, DoctorWho()), EpisodeFileStyle.TitleThenCode, saveClearMatches: true);
        Assert.Contains(plan.Notes!.Flags, f => f.Contains("says season 1"));
    }

    [Fact]
    public void A_movie_in_a_tv_run_is_held_as_a_movie()
    {
        var disc = new DiscInfo(DiscType.BluRay, "INCEPTION", null, [T(0, 148, 30), T(1, 3)]);
        var plan = AutoRipPlanner.Plan("/dev/sr0", disc, Tv("Doctor Who", 2, 4, null), EpisodeFileStyle.TitleThenCode, saveClearMatches: true);

        Assert.True(plan.Job!.HoldForReview);
        Assert.Equal(LibraryKind.Movie, plan.Notes!.Kind);
        Assert.Null(plan.NextEpisode);
    }

    [Fact]
    public void A_tv_disc_in_a_movie_run_is_held_with_its_episodes_read_too()
    {
        var settings = new AutoRipSettings(LibraryKind.Movie, "/lib/Movies", "/lib/Shows");
        var plan = AutoRipPlanner.Plan("/dev/sr0", TvSpan(), settings, EpisodeFileStyle.TitleThenCode, saveClearMatches: true);

        Assert.True(plan.Job!.HoldForReview);
        Assert.Contains(plan.Notes!.Flags, f => f.StartsWith("Looks like a TV disc"));
        Assert.Superset(new HashSet<int> { 1, 2, 3, 4, 5 }, plan.Job.Titles.Select(t => t.Title.Id).ToHashSet());
    }

    [Theory]
    [InlineData("DOCTOR_WHO_S1_D4", 1)]
    [InlineData("FRIENDS SEASON 3", 3)]
    [InlineData("SHERLOCK_S02_DISC1", 2)]
    [InlineData("TOY_STORY_3", null)]
    [InlineData("DVD_VIDEO", null)]
    public void Seasons_are_read_from_labels(string label, int? season) => Assert.Equal(season, AutoRipPlanner.SeasonInLabel(label));

    [Theory]
    [InlineData("DOCTOR_WHO_S1_D4", "Doctor Who", true)]
    [InlineData("DW_SERIES_2", "Doctor Who", true)]
    [InlineData("FRIENDS_S1", "Doctor Who", false)]
    public void Labels_are_matched_to_the_series(string label, string series, bool match) =>
        Assert.Equal(match, AutoRipPlanner.LabelMatchesSeries(label, series));

    [Fact]
    public void Generic_labels_name_nothing()
    {
        Assert.True(AutoRipPlanner.IsGeneric("DVD_VIDEO"));
        Assert.True(AutoRipPlanner.IsGeneric("DISC_1"));
        Assert.False(AutoRipPlanner.IsGeneric("INCEPTION"));
    }

    [Fact]
    public void The_same_disc_has_the_same_fingerprint()
    {
        var path = Path.Combine(Path.GetTempPath(), "rewind-history-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            new RipHistory(path).Add(TvSpan());
            Assert.NotNull(new RipHistory(path).Find(TvSpan()));
            Assert.Null(new RipHistory(path).Find(new DiscInfo(DiscType.Dvd, "OTHER", null, [T(0, 90)])));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_disc_is_skipped_only_while_its_saved_files_are_there()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rewind-history-" + Guid.NewGuid().ToString("N"));
        var lib = Path.Combine(dir, "Shows");
        var path = Path.Combine(dir, "ripped-discs.json");
        Directory.CreateDirectory(Path.Combine(lib, "Season 01"));
        var files = new[] { Path.Combine(lib, "Season 01", "a.mkv"), Path.Combine(lib, "Season 01", "b.mkv") };
        try
        {
            var history = new RipHistory(path);
            history.Add(TvSpan(), "job1");
            Assert.Equal(RipHistoryStatus.WaitingForReview, history.Check(TvSpan(), id => id == "job1").Status);
            Assert.Equal(RipHistoryStatus.Rip, history.Check(TvSpan(), _ => false).Status);

            foreach (var f in files) File.WriteAllText(f, "x");
            history.Saved("job1", files, [lib]);
            Assert.Equal(RipHistoryStatus.StillSaved, new RipHistory(path).Check(TvSpan(), _ => false).Status);
            Assert.Equal(files, history.FilesOf("job1"));

            File.Delete(files[0]);
            var check = history.Check(TvSpan(), _ => false);
            Assert.Equal(RipHistoryStatus.Rip, check.Status);
            Assert.Equal(1, check.Missing);

            // An unmounted NAS: the library folder is gone (or empty), which isn't the files being deleted.
            Directory.Delete(lib, true);
            Assert.Equal(RipHistoryStatus.LibraryUnreachable, history.Check(TvSpan(), _ => false).Status);

            history.Forget("job1");
            Assert.Null(history.Find(TvSpan()));
        }
        finally { Directory.Delete(dir, true); }
    }
}
