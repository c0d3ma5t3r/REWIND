using Rewind.Core.Discs;
using Rewind.Core.Metadata;
using Rewind.Core.Naming;
using Rewind.Core.Ripping;

namespace Rewind.Core.Tests;

public class DiscOrderTests
{
    private const string Set = "DR_WHO_COMPLETE_SERIES_2018_D";

    private static readonly EpisodeGuide Guide =
        new(TvMazeClient.ParseEpisodes(string.Join('\n', FakeProcessRunner.Fixture("tvmaze-doctor-who-episodes.json"))));

    private static NumberedDisc Disc(int number, string first, string last, bool inDoubt = false) =>
        new(Set + number, DiscOrder.ParseCode(first), DiscOrder.ParseCode(last), inDoubt);

    private static DiscStart Start(int number, (int, int) next, bool typed = false, string? last = null, params NumberedDisc[] known) =>
        DiscOrder.StartFor(Set + number, next, typed, known, last, Guide);

    private static string[] Sorted(params (string Label, int At)[] discs) =>
        DiscOrder.Sort(discs, d => d.Label, d => d.At).Select(d => d.Label).ToArray();

    [Fact]
    public void A_box_set_goes_by_disc_number_whatever_order_it_went_in() =>
        Assert.Equal([Set + 2, Set + 3, Set + 10], Sorted((Set + 10, 1), (Set + 3, 2), (Set + 2, 3)));

    [Fact]
    public void The_last_disc_of_a_season_comes_before_the_first_of_the_next() =>
        Assert.Equal(["SHOW_S1_D4", "SHOW_S2_D1"], Sorted(("SHOW_S2_D1", 1), ("SHOW_S1_D4", 1)));

    [Fact]
    public void Discs_without_numbers_go_by_when_they_were_inserted() =>
        Assert.Equal(["B", Set + 1, Set + 2, "A"], Sorted(("A", 4), (Set + 2, 2), ("B", 1), (Set + 1, 3)));

    [Fact]
    public void The_next_disc_carries_on_from_the_last() =>
        Assert.Equal(new DiscStart(1, 7), Start(2, (1, 7), known: Disc(1, "S01E01", "S01E06")));

    [Fact]
    public void A_disc_whose_predecessor_is_missing_is_in_doubt()
    {
        Assert.Contains("disc 1 hasn't been read", Start(2, (1, 1)).Doubt);
        Assert.Contains("disc 2 hasn't been read", Start(3, (1, 7), known: Disc(1, "S01E01", "S01E06")).Doubt);
        Assert.Contains("isn't certain", Start(3, (1, 7), known: Disc(2, "S01E01", "S01E06", inDoubt: true)).Doubt);
    }

    [Fact]
    public void After_the_list_is_cleared_the_last_disc_is_remembered()
    {
        Assert.Null(Start(9, (3, 1), last: Set + 8).Doubt);
        Assert.NotNull(Start(9, (3, 1), last: Set + 7).Doubt);
    }

    [Fact]
    public void A_late_first_disc_starts_where_the_later_ones_did()
    {
        var start = Start(1, (2, 4), known: [Disc(2, "S01E01", "S01E06", inDoubt: true), Disc(3, "S01E07", "S02E03", inDoubt: true)]);
        Assert.Equal(new DiscStart(1, 1, IsLate: true), start);
    }

    [Fact]
    public void A_disc_read_again_after_it_failed_gets_its_place_back()
    {
        var start = Start(2, (2, 4), known: [Disc(1, "S01E01", "S01E06"), Disc(2, "S01E07", "S01E12"), Disc(3, "S01E13", "S02E03")]);
        Assert.Equal(new DiscStart(1, 7, IsLate: true), start);
    }

    [Fact]
    public void A_late_disc_after_a_season_end_starts_the_next_season()
    {
        var start = Start(3, (2, 9), known: [Disc(2, "S01E07", "S01E13"), Disc(4, "S02E04", "S02E08")]);
        Assert.Equal((2, 1), (start.Season, start.Episode));
    }

    [Fact]
    public void A_typed_start_wins_over_earlier_rips() =>
        Assert.Equal(new DiscStart(1, 1), Start(1, (1, 1), typed: true, known: [Disc(1, "S02E01", "S02E06"), Disc(2, "S02E07", "S02E12")]));

    private static AutoRipPlan Plan(string? doubt = null, Dictionary<string, string>? used = null) =>
        AutoRipPlanner.Plan("/dev/sr0",
            Rewind.Core.Ripping.MakeMkv.MakeMkvInfoParser.Parse(FakeProcessRunner.Fixture("makemkv-info-dvd-tv-span.txt")),
            new AutoRipSettings(LibraryKind.TvShow, "/lib/Movies", "/lib/Shows", Show: new BatchShow(new SeriesName("Doctor Who", 2005), 1, 13, Guide))
            {
                OrderDoubt = doubt,
                UsedEpisodes = used ?? [],
            },
            EpisodeFileStyle.TitleThenCode, saveClearMatches: true);

    [Fact]
    public void Doubts_about_the_order_are_never_saved_unasked()
    {
        Assert.False(Plan().Job!.HoldForReview);
        Assert.True(Plan(DiscOrder.DoubtPrefix + "x").Job!.HoldForReview);
        var clash = Plan(used: new() { ["S02E01"] = Set + 9 });
        Assert.True(clash.Job!.HoldForReview);
        Assert.Contains(clash.Notes!.Flags, f => f.Contains("S02E01 is already an episode of " + Set + 9));
    }

    [Fact]
    public void A_held_disc_is_numbered_on_from_the_disc_that_came_late()
    {
        var plan = Plan(DiscOrder.DoubtPrefix + "x");
        var lengths = plan.Notes!.EpisodeLengths(plan.Job!.Titles.Select(t => t.Title).ToList());

        var unsettled = AutoRipPlanner.Renumber(plan.Notes, lengths, 1, 13, Guide, [], orderSettled: false);
        Assert.Contains(unsettled.Flags, DiscOrder.IsDoubt);

        var settled = AutoRipPlanner.Renumber(plan.Notes with { Episodes = [] }, lengths, 1, 13, Guide, [], orderSettled: true);
        Assert.True(settled.IsClear, string.Join(" | ", settled.Flags));
        Assert.Equal(["S01E13", "S00E01", "S02E01", "S02E02", "S02E03"], settled.Episodes.Select(e => e.Code));
    }
}
