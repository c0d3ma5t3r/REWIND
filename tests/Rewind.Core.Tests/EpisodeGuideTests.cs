using Rewind.Core.Discs;
using Rewind.Core.Metadata;
using Rewind.Core.Naming;
using Rewind.Core.Ripping;

namespace Rewind.Core.Tests;

public class EpisodeGuideTests : IDisposable
{
    [Fact]
    public void A_special_as_long_as_an_episode_does_not_take_its_place()
    {
        var guide = new EpisodeGuide([
            new TvEpisode(3, 12, "The Sound of Drums", 45), new TvEpisode(3, null, "The Infinite Quest", 45),
            new TvEpisode(3, 13, "Last of the Time Lords", 45), new TvEpisode(3, null, "Voyage of the Damned", 75),
            new TvEpisode(4, 1, "Partners in Crime", 45)]);
        TimeSpan[] lengths = [TimeSpan.FromMinutes(44), TimeSpan.FromMinutes(45), TimeSpan.FromMinutes(72)];

        var matches = guide.Assign(3, 12, lengths);

        Assert.Equal(["The Sound of Drums", "Last of the Time Lords", "Voyage of the Damned"], matches.Select(m => m.Slot.Title));
        Assert.Equal("The Infinite Quest", guide.Lookalike(matches[1].Slot, lengths[1])?.Title);
        Assert.Null(guide.Lookalike(matches[1].Slot, lengths[1], [new TakenSpecial(1, "TheInfiniteQuest")]));
        Assert.Null(guide.Lookalike(matches[0].Slot, lengths[0]));
        Assert.Equal(matches.Select(m => m.Slot.Title), guide.Realign(matches.Select(m => new EpisodeRow(m.Slot, m.Length)).ToList()).Select(m => m.Slot.Title));
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "rewind-guide-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    /// <summary>TVmaze's Doctor Who (2005) list, series 1 to the start of series 3, captured December 2026.</summary>
    private static EpisodeGuide DoctorWho() =>
        new(TvMazeClient.ParseEpisodes(string.Join('\n', FakeProcessRunner.Fixture("tvmaze-doctor-who-episodes.json"))));

    /// <summary>TVmaze's runtimes: 77 for The Day of the Doctor, 45 for Deep Breath, which really runs 1:16:43.</summary>
    private static EpisodeGuide Series7To8() => new(
    [
        new TvEpisode(7, 13, "The Name of the Doctor", 45), new TvEpisode(7, null, "The Day of the Doctor", 77),
        new TvEpisode(7, null, "The Time of the Doctor", 60), new TvEpisode(8, 1, "Deep Breath", 45),
        new TvEpisode(8, 2, "Into the Dalek", 45), new TvEpisode(8, 3, "Robot of Sherwood", 45), new TvEpisode(8, 4, "Listen", 45),
    ]);

    private static TimeSpan Min(double m) => TimeSpan.FromMinutes(m);

    [Fact]
    public void Specials_are_numbered_in_season_zero_and_placed_before_the_next_season()
    {
        var guide = DoctorWho();
        var bornAgain = guide.Slots.Single(s => s.Title == "Born Again");
        var christmas = guide.Slots.Single(s => s.Title == "The Christmas Invasion");

        Assert.Equal((0, 1, 2, 1), (bornAgain.Season, bornAgain.Episode, bornAgain.AirsBeforeSeason, bornAgain.AirsBeforeEpisode));
        Assert.Equal((0, 2, 2), (christmas.Season, christmas.Episode, christmas.AirsBeforeSeason));
        Assert.Equal(Min(60), christmas.Runtime);
    }

    [Fact]
    public void Clarks_disc_runs_from_series_one_through_the_special_into_series_two()
    {
        // The Parting of the Ways, The Christmas Invasion, then New Earth, Tooth and Claw, School Reunion.
        var matches = DoctorWho().Assign(1, 13, [Min(44.5), Min(59.8), Min(44.6), Min(45.2), Min(44.4)]);

        Assert.Equal(["S01E13", "S00E02", "S02E01", "S02E02", "S02E03"], matches.Select(m => m.Slot.Code));
        Assert.Equal(["The Parting of the Ways", "The Christmas Invasion", "New Earth", "Tooth and Claw", "School Reunion"],
            matches.Select(m => m.Slot.Title));
        Assert.All(matches, m => Assert.True(m.LengthMatches));
    }

    [Fact]
    public void After_the_last_episode_of_a_season_the_next_disc_starts_the_next_season()
    {
        var guide = DoctorWho();
        Assert.Equal((3, 1), guide.NextAfter(new EpisodeSlot(2, 13)));

        // A count left at S02E14 (as before this fix) rolls over too, past The Runaway Bride when no title fits it.
        Assert.Equal(["S03E01", "S03E02"], guide.Assign(2, 14, [Min(44.8), Min(45.1)]).Select(m => m.Slot.Code));

        // A disc that begins with the special picks it up, from either starting point.
        Assert.Equal(["The Runaway Bride", "Smith and Jones"], guide.Assign(3, 1, [Min(59.5), Min(44.8)]).Select(m => m.Slot.Title));
        Assert.Equal(["The Runaway Bride", "Smith and Jones"], guide.Assign(2, 14, [Min(59.5), Min(44.8)]).Select(m => m.Slot.Title));
    }

    [Fact]
    public void A_long_season_opener_is_not_taken_for_a_special_already_saved()
    {
        var guide = Series7To8();
        TakenSpecial[] saved = [new(11, "TheDayoftheDoctor")];

        Assert.Equal(["S08E01", "S08E02"], guide.Assign(8, 1, [Min(76.7), Min(47.1)], saved).Select(m => m.Slot.Code));
        Assert.Equal(["S08E01", "S08E02"], guide.Assign(7, 14, [Min(76.7), Min(47.1)], saved).Select(m => m.Slot.Code));
        // Not saved yet: the disc may well begin with it.
        Assert.Equal("The Day of the Doctor", guide.Assign(8, 1, [Min(76.7), Min(47.1)])[0].Slot.Title);
        // A disc that runs through it still has it, saved before or not.
        Assert.Equal("The Day of the Doctor", guide.Assign(7, 13, [Min(45), Min(76.7)], saved)[1].Slot.Title);
    }

    [Fact]
    public void A_typed_start_decides_the_first_title_whatever_its_length()
    {
        var guide = Series7To8();
        // Series 8 disc 1, with The Day of the Doctor (77 minutes) not in the library.
        var matches = guide.Assign(8, 1, [Min(76.7), Min(47.1), Min(46.6), Min(48.1)], exactStart: true);

        Assert.Equal(["S08E01", "S08E02", "S08E03", "S08E04"], matches.Select(m => m.Slot.Code));
        Assert.Equal(["Deep Breath", "Into the Dalek", "Robot of Sherwood", "Listen"], matches.Select(m => m.Slot.Title));
        // Specials after the start are still matched, and a special can be the start itself.
        Assert.Equal("The Day of the Doctor", guide.Assign(7, 13, [Min(45), Min(76.7)], exactStart: true)[1].Slot.Title);
        Assert.Equal(["S00E01", "S00E02"], guide.Assign(0, 1, [Min(45), Min(60)], exactStart: true).Select(m => m.Slot.Code));
    }

    [Fact]
    public void Auto_rip_holds_a_disc_whose_first_title_could_be_a_special_or_a_long_opener()
    {
        TitleInfo T(int id, double minutes) => new(id, null, Min(minutes), 1_000_000 + id, 6, null, null, []);
        var disc = new DiscInfo(DiscType.Dvd, "DR_WHO_COMPLETE_SERIES_2018_D23", null, [T(0, 76.7), T(1, 47.1), T(2, 46.6), T(3, 48.1), T(4, 218.5)]);
        var settings = new AutoRipSettings(LibraryKind.TvShow, "/lib/Movies", "/lib/Shows",
            Show: new BatchShow(new Rewind.Core.Naming.SeriesName("Dr Who", 2005), 8, 1, Series7To8()));

        var plan = AutoRipPlanner.Plan("/dev/sr0", disc, settings, Rewind.Core.Naming.EpisodeFileStyle.TitleThenCode, saveClearMatches: true);

        Assert.True(plan.Job!.HoldForReview);
        Assert.Contains(plan.Notes!.Flags, f => f.Contains("The Day of the Doctor", StringComparison.Ordinal) && f.Contains("S08E01", StringComparison.Ordinal));
    }

    [Fact]
    public void Scanned_disc_with_a_special_matches_from_its_titles()
    {
        var disc = Rewind.Core.Ripping.MakeMkv.MakeMkvInfoParser.Parse(FakeProcessRunner.Fixture("makemkv-info-dvd-tv-span.txt"));
        var episodes = EpisodeDetector.Detect(disc.Titles).Episodes;
        Assert.Equal([1, 2, 3, 4, 5], episodes.Select(t => t.Id));

        var matches = DoctorWho().Assign(1, 13, episodes.Select(t => t.Duration).ToList());
        Assert.Equal(["S01E13", "S00E02", "S02E01", "S02E02", "S02E03"], matches.Select(m => m.Slot.Code));
    }

    [Fact]
    public void Batch_plans_a_tv_disc_and_the_next_disc_carries_on_after_its_last_episode()
    {
        var disc = Rewind.Core.Ripping.MakeMkv.MakeMkvInfoParser.Parse(FakeProcessRunner.Fixture("makemkv-info-dvd-tv-span.txt"));
        var show = new BatchShow(new Rewind.Core.Naming.SeriesName("Doctor Who", 2005), 1, 13, DoctorWho());

        var plan = BatchPlanner.PlanTv("/dev/sr0", disc, "/lib/Shows", show)!;

        Assert.Equal("S01E13–S02E03", plan.Range);
        Assert.Equal((2, 4), (plan.NextSeason, plan.NextEpisode));
        Assert.Equal(5, plan.Job.Titles.Count);
        Assert.True(plan.Job.Automatic);
        Assert.Contains(plan.Job.Titles, t => t.TargetPath.EndsWith("Season 00/TheChristmasInvasionS00E01.mkv", StringComparison.Ordinal));
        Assert.NotNull(plan.Job.Titles.Single(t => t.TargetPath.Contains("Season 00", StringComparison.Ordinal)).Sidecars);
    }

    [Fact]
    public void Specials_are_numbered_in_the_order_they_reach_the_library()
    {
        static EpisodeMatch Special(int tvmazeNumber, string title) => new(new EpisodeSlot(0, tvmazeNumber, title, AirsBeforeSeason: 3), Min(60), true);
        var disc = new List<EpisodeMatch> { new(new EpisodeSlot(2, 13, "Doomsday"), Min(45), true), Special(3, "The Runaway Bride") };

        // Nothing saved yet: the first special is S00E01, whatever TVmaze's count (Born Again, a minisode, was 1).
        Assert.Equal(["S02E13", "S00E01"], SpecialNumbers.Renumber(disc, []).Select(m => m.Slot.Code));

        // One saved and one waiting for review: the next is S00E03.
        Assert.Equal("S00E03", SpecialNumbers.Renumber(disc,
            [SpecialNumbers.FromPath("/s/Doctor Who (2005)/Season 00/TheChristmasInvasionS00E01.mkv")!, new TakenSpecial(2, "Voyage of the Damned")])[1].Slot.Code);

        // Saved before under its title, in either naming style: it keeps its number.
        Assert.Equal("S00E07", SpecialNumbers.Renumber(disc,
            [SpecialNumbers.FromPath("/s/Doctor Who (2005)/Season 00/Doctor Who S00E07 The Runaway Bride.mkv")!, new TakenSpecial(9, "A Christmas Carol")])[1].Slot.Code);
    }

    [Fact]
    public void Batch_numbers_specials_after_those_in_the_library_folder()
    {
        var root = Directory.CreateTempSubdirectory("rewind-specials").FullName;
        try
        {
            var series = new Rewind.Core.Naming.SeriesName("Doctor Who", 2005);
            Directory.CreateDirectory(SpecialNumbers.FolderOf(root, series));
            File.WriteAllText(Path.Combine(SpecialNumbers.FolderOf(root, series), "AChristmasCarolS00E04.mkv"), "");
            var disc = Rewind.Core.Ripping.MakeMkv.MakeMkvInfoParser.Parse(FakeProcessRunner.Fixture("makemkv-info-dvd-tv-span.txt"));

            var plan = BatchPlanner.PlanTv("/dev/sr0", disc, root, new BatchShow(series, 1, 13, DoctorWho()))!;

            var special = plan.Job.Titles.Single(t => t.TargetPath.Contains("Season 00", StringComparison.Ordinal));
            Assert.EndsWith("TheChristmasInvasionS00E05.mkv", special.TargetPath, StringComparison.Ordinal);
            Assert.Contains("<episode>5</episode>", special.Sidecars!.Values.Single().Content, StringComparison.Ordinal);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Batch_without_a_guide_counts_up_in_the_season()
    {
        var disc = Rewind.Core.Ripping.MakeMkv.MakeMkvInfoParser.Parse(FakeProcessRunner.Fixture("makemkv-info-dvd-tv-span.txt"));
        var show = new BatchShow(new Rewind.Core.Naming.SeriesName("Doctor Who"), 3, 6);

        var plan = BatchPlanner.PlanTv("/dev/sr0", disc, "/lib/Shows", show)!;

        Assert.Equal("S03E06–S03E10", plan.Range);
        Assert.Equal((3, 11), (plan.NextSeason, plan.NextEpisode));
    }

    [Fact]
    public void Batch_skips_a_tv_disc_with_no_episodes()
    {
        var disc = new DiscInfo(DiscType.Dvd, "EXTRAS", null, [new TitleInfo(0, null, TimeSpan.FromMinutes(5), 1, 0, null, null, [])]);
        Assert.Null(BatchPlanner.PlanTv("/dev/sr0", disc, "/lib/Shows", new BatchShow(new Rewind.Core.Naming.SeriesName("X"), 1, 1)));
    }

    [Fact]
    public void A_special_that_does_not_fit_a_title_is_passed_over()
    {
        // No special on this disc: after S01E13 comes S02E01, not the 60-minute special.
        var matches = DoctorWho().Assign(1, 13, [Min(45), Min(45)]);
        Assert.Equal(["S01E13", "S02E01"], matches.Select(m => m.Slot.Code));
    }

    [Fact]
    public void A_title_of_the_wrong_length_is_flagged()
    {
        var matches = DoctorWho().Assign(2, 1, [Min(45), Min(95)]);
        Assert.Equal([true, false], matches.Select(m => m.LengthMatches));
    }

    [Fact]
    public void Without_a_start_in_the_guide_episodes_count_up_in_one_season()
    {
        var matches = EpisodeGuide.Sequential(4, 6, [Min(22), Min(22)]);
        Assert.Equal(["S04E06", "S04E07"], matches.Select(m => m.Slot.Code));
        Assert.All(matches, m => Assert.Null(m.LengthMatches));
    }

    [Fact]
    public void Special_nfo_says_where_it_aired()
    {
        var nfo = new EpisodeSlot(0, 2, "The Christmas Invasion & more", AirsBeforeSeason: 2, AirsBeforeEpisode: 1).SpecialNfo();
        Assert.Contains("<title>The Christmas Invasion &amp; more</title>", nfo);
        Assert.Contains("<season>0</season>", nfo);
        Assert.Contains("<episode>2</episode>", nfo);
        Assert.Contains("<airsbefore_season>2</airsbefore_season>", nfo);
        Assert.DoesNotContain("airsbefore_episode", nfo);
        Assert.Contains("<airsbefore_episode>7</airsbefore_episode>", (new EpisodeSlot(0, 3, AirsBeforeSeason: 2, AirsBeforeEpisode: 7)).SpecialNfo());
    }

    [Fact]
    public void Planner_puts_each_title_in_its_own_season_and_writes_the_special_nfo()
    {
        var titles = Enumerable.Range(1, 3).Select(i => new TitleInfo(i, null, Min(45), 100, 6, null, null, [])).ToList();
        var plan = RipPlanner.Plan(new RipRequest
        {
            Kind = LibraryKind.TvShow,
            Root = "/s",
            Titles = titles,
            Series = new SeriesName("Dr Who", ImdbId: "tt0436992"),
            Episodes =
            [
                new EpisodeSlot(1, 13, "The Parting of the Ways"),
                new EpisodeSlot(0, 2, "The Christmas Invasion", AirsBeforeSeason: 2, AirsBeforeEpisode: 1),
                new EpisodeSlot(2, 1, "New Earth"),
            ],
        });

        Assert.Equal(
            [
                "/s/Dr Who [imdbid-tt0436992]/Season 01/ThePartingoftheWaysS01E13.mkv",
                "/s/Dr Who [imdbid-tt0436992]/Season 00/TheChristmasInvasionS00E02.mkv",
                "/s/Dr Who [imdbid-tt0436992]/Season 02/NewEarthS02E01.mkv",
            ],
            plan.Select(p => p.TargetPath));
        Assert.Null(plan[0].Sidecars);
        var nfo = Assert.Single(plan[1].Sidecars!).Value;
        Assert.Equal("/s/Dr Who [imdbid-tt0436992]/Season 00/TheChristmasInvasionS00E02.nfo", nfo.Path);
    }

    [Fact]
    public async Task Queue_saves_the_special_nfo_beside_it()
    {
        await using var queue = new RipQueue(new StubRipper(), new RipQueueOptions { StartGap = TimeSpan.Zero, FreeSpace = _ => null });
        var target = Path.Combine(_root, "Show", "Season 00", "SpecialS00E01.mkv");
        var nfo = Path.ChangeExtension(target, ".nfo");
        var title = new TitleInfo(0, null, Min(60), 100, 6, null, null, []);
        var job = new RipJob("/dev/sr0", "DISC", _root,
            [new PlannedTitle(title, target) { Sidecars = new Dictionary<string, Sidecar> { [target] = new(nfo, "<episodedetails/>") } }]);
        var done = new TaskCompletionSource();
        queue.JobChanged += j => { if (j.State is RipJobState.Done or RipJobState.Failed) done.TrySetResult(); };

        queue.Enqueue(job);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(RipJobState.Done, job.State);
        Assert.Equal("<episodedetails/>", await File.ReadAllTextAsync(nfo, TestContext.Current.CancellationToken));
    }

    private sealed class StubRipper : IDiscRipper
    {
        public Task<string?> GetVersionAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("stub");

        public Task<DiscInfo> ScanAsync(string device, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string> RipTitleAsync(string device, int titleId, string outputDirectory, IProgress<RipProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(outputDirectory);
            var file = Path.Combine(outputDirectory, "title.mkv");
            File.WriteAllText(file, "mkv");
            return Task.FromResult(file);
        }
    }
}
