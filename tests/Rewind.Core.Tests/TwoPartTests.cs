using Rewind.Core.Discs;
using Rewind.Core.Metadata;
using Rewind.Core.Naming;
using Rewind.Core.Ripping;

namespace Rewind.Core.Tests;

/// <summary>Discs with extras among the episodes, a two-parter in one title, or their episodes out of order.</summary>
public class TwoPartTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromMinutes(60);

    private static TitleInfo T(int id, double minutes) => new(id, null, TimeSpan.FromMinutes(minutes), 1000 + id, 6, null, null, []);

    private static EpisodeGuess Detect(TimeSpan? runtime, params double[] minutes) =>
        EpisodeDetector.Detect(minutes.Select((m, i) => T(i, m)).ToList(), runtime);

    /// <summary>Criminal Minds as TVmaze lists it, with 60-minute slots.</summary>
    private static EpisodeGuide Guide() => new([
        new TvEpisode(1, 21, "Secrets and Lies", 60), new TvEpisode(1, 22, "The Fisher King (1)", 60),
        new TvEpisode(2, 1, "The Fisher King (2)", 60), new TvEpisode(2, 2, "P911", 60), new TvEpisode(2, 3, "The Perfect Storm", 60),
        new TvEpisode(2, 4, "Psychodrama", 60), new TvEpisode(2, 5, "Aftermath", 60),
        new TvEpisode(4, 23, "Roadkill", 60), new TvEpisode(4, 24, "Amplification", 60),
        new TvEpisode(4, 25, "To Hell... (1)", 60), new TvEpisode(4, 26, "To Hell... (2)", 60),
        new TvEpisode(5, 1, "Nameless, Faceless", 60),
    ]);

    [Theory]
    [InlineData(null)]
    [InlineData(60)]
    public void Extras_are_not_episodes(int? runtime)
    {
        TimeSpan? r = runtime is { } m ? TimeSpan.FromMinutes(m) : null;
        Assert.Equal([0, 1, 2, 3], Detect(r, 42.5, 42.1, 42.7, 42.3, 28).Episodes.Select(t => t.Id));
        Assert.Equal([0, 1], Detect(r, 42.5, 42.1, 22, 14, 9.5).Episodes.Select(t => t.Id));
    }

    [Fact]
    public void An_extra_of_half_an_hour_is_pointed_out() =>
        Assert.Equal([4], Detect(Hour, 42.5, 42.1, 42.7, 42.3, 28).Unsure.Select(t => t.Id));

    [Fact]
    public void A_short_episode_that_play_all_includes_is_one() =>
        Assert.Equal([0, 1, 2, 3], Detect(null, 42.5, 42.1, 42.7, 28, 155.3).Episodes.Select(t => t.Id));

    [Fact]
    public void Extras_that_add_up_to_an_episode_do_not_make_it_play_all()
    {
        var guess = Detect(Hour, 42.5, 42.1, 21, 21.3);
        Assert.Equal([0, 1], guess.Episodes.Select(t => t.Id));
        Assert.Empty(guess.PlayAll);
    }

    [Fact]
    public void The_last_episode_alone_with_extras_is_found()
    {
        var guess = Detect(Hour, 42.5, 20, 18, 12);
        Assert.Equal(EpisodeLayout.SeparateTitles, guess.Layout);
        Assert.Equal([0], guess.Episodes.Select(t => t.Id));
    }

    [Theory]
    [InlineData(60, new[] { 42.5, 84.9 })]
    [InlineData(60, new[] { 42.5, 42.1, 42.7, 84.9 })]
    [InlineData(null, new[] { 42.5, 42.1, 42.7, 84.9 })]
    [InlineData(60, new[] { 42.5, 42.1, 42.7, 84.9, 212.2 })]
    public void A_two_parter_in_one_title_is_kept(int? runtime, double[] minutes)
    {
        var guess = Detect(runtime is { } m ? TimeSpan.FromMinutes(m) : null, minutes);
        var two = Array.IndexOf(minutes, 84.9);
        Assert.Equal(Enumerable.Range(0, two + 1), guess.Episodes.Select(t => t.Id));
        Assert.Equal([two], guess.Doubles.Select(t => t.Id));
        Assert.Equal(minutes.Length - two - 1, guess.PlayAll.Count);
    }

    [Fact]
    public void Two_episodes_and_their_play_all_are_told_from_a_two_parter_by_the_second()
    {
        Assert.Equal([2], Detect(Hour, 42.5, 42.1, 84.6).PlayAll.Select(t => t.Id));
        var near = Detect(Hour, 42.5, 42.1, 85.5);
        Assert.Equal([0, 1, 2], near.Episodes.Select(t => t.Id));
        Assert.Equal(2, near.MaybePlayAll?.Id);
    }

    private static AutoRipPlan Plan(int season, int next, params double[] minutes) => AutoRipPlanner.Plan("/dev/sr0",
        new DiscInfo(DiscType.Dvd, $"CRIMINAL_MINDS_S{season}_D7", null, minutes.Select((m, i) => T(i, m)).ToList()),
        new AutoRipSettings(LibraryKind.TvShow, "/lib/Movies", "/lib/Shows", Show: new BatchShow(new SeriesName("Criminal Minds", 2005), season, next, Guide())),
        EpisodeFileStyle.TitleThenCode, saveClearMatches: true);

    [Fact]
    public void A_two_parter_is_saved_under_both_numbers_and_the_next_disc_follows_it()
    {
        var plan = Plan(4, 23, 42.5, 42.1, 84.9);
        Assert.Equal(["S04E23", "S04E24", "S04E25-E26"], plan.Notes!.Episodes.Select(e => e.Code));
        Assert.Equal((5, 1), (plan.NextSeason, plan.NextEpisode));

        var notes = ReviewNotes.FromJson(plan.Notes.ToJson())!;
        Assert.Equal(plan.Notes.Episodes, notes.Episodes);
        var read = new[] { T(0, 42.5), T(1, 42.1), T(2, 84.9) };
        Assert.Equal("/lib/Shows/Criminal Minds (2005)/Season 04/ToHellS04E25-E26.mkv", RipPlanner.Plan(notes.ToRequest(read))[2].TargetPath);

        var again = Guide().Realign(notes.Episodes.Select((e, i) => new EpisodeRow(e, read[i].Duration, IsFixed: i == 2)).ToList());
        Assert.Equal(["S04E23", "S04E24", "S04E25-E26"], again.Select(m => m.Slot.Code));
    }

    [Fact]
    public void A_shuffled_disc_shows_its_lowest_to_highest_number()
    {
        Assert.Equal("S02E01–S02E04", EpisodeSlot.RangeOf([new(2, 2), new(2, 4), new(2, 1), new(2, 3)]));
        Assert.Equal("S04E23–S04E25-E26", EpisodeSlot.RangeOf([new EpisodeSlot(4, 25) { LastEpisode = 26 }, new(4, 23)]));
        Assert.Equal("S02E01–S02E03", EpisodeSlot.RangeOf([new(0, 2), new(2, 1), new(2, 3)]));

        // An entry kept from an older version.
        var kept = new DiscProgress("j", "CM", "CM_D1", "S02E02–S02E03", DiscProgressState.Saved, null, DateTimeOffset.UnixEpoch,
            [new("S02E02", null), new("S02E04", null), new("S02E01", null), new("S02E03", null)]);
        Assert.Equal("S02E01–S02E04", kept.Holds);
        Assert.Equal("Inception (2010)", (kept with { Episodes = null, Covers = "Inception (2010)" }).Holds);

        var saving = new RipJob("/dev/sr0", "CM_D1", "/r", new[] { 2, 4, 1, 3 }.Select((e, i) => new PlannedTitle(T(i, 42), $"/r/ShowS02E0{e}.mkv")).ToList());
        Assert.Equal("S02E01–S02E04", SessionProgress.CoversOf(saving));
    }

    [Fact]
    public void Re_check_gives_a_shuffled_discs_unknown_row_the_episode_that_is_left()
    {
        var length = TimeSpan.FromMinutes(42);
        var rows = Guide().Realign([new(new(2, 2), length, true), new(new(2, 4), length, true), new(new(2, 1), length, true), new(new(2, 4), length), new(new(2, 5), length)]);
        Assert.Equal(["S02E02", "S02E04", "S02E01", "S02E03", "S02E05"], rows.Select(m => m.Slot.Code));
    }

    private static ReviewNotes Checked(params (EpisodeSlot Name, EpisodeSlot? Match)[] rows) => new()
    {
        Kind = LibraryKind.TvShow,
        Episodes = rows.Select(r => r.Name).ToList(),
        SubtitleChecks = rows.Select(r => new Rewind.Core.Subtitles.EpisodeCheck { Match = r.Match }).ToList(),
    };

    [Fact]
    public void Names_are_filled_in_when_every_row_matches_a_different_episode()
    {
        // Criminal Minds season 2, disc 1, as Clark's disc stores it.
        var notes = Checked((new(2, 1), new(2, 2, "P911")), (new(2, 2), new(2, 4, "Psychodrama")),
            (new(2, 3), new(2, 1, "The Fisher King (2)")), (new(2, 4), new(2, 3, "The Perfect Storm")));
        Assert.Equal(["P911", "Psychodrama", "The Fisher King (2)", "The Perfect Storm"], AutoRipPlanner.NamedBySubtitles(notes)!.Select(e => e.Title));

        Assert.Null(AutoRipPlanner.NamedBySubtitles(notes with { Typed = [TypedByHand.None, TypedByHand.Number] }));
        Assert.Null(AutoRipPlanner.NamedBySubtitles(Checked((new(2, 1), new(2, 2)), (new(2, 2), new(2, 2)))));
        Assert.Null(AutoRipPlanner.NamedBySubtitles(Checked((new(2, 1), new(2, 2)), (new(2, 2), null))));
        Assert.Null(AutoRipPlanner.NamedBySubtitles(Checked((new(2, 1, "Mine"), new(2, 1, "The Fisher King (2)")), (new(2, 2), new(2, 2)))));
        Assert.Null(AutoRipPlanner.NamedBySubtitles(Checked((new(4, 24), new(4, 25)), (new(4, 25), new EpisodeSlot(4, 25) { LastEpisode = 26 }))));
    }

    [Fact]
    public void Parts_of_ordinary_length_stay_two_episodes() =>
        Assert.Equal(["S04E25", "S04E26"], Guide().Assign(4, 25, [TimeSpan.FromMinutes(42), TimeSpan.FromMinutes(43)]).Select(m => m.Slot.Code));

    [Fact]
    public void A_double_length_title_without_a_pair_of_names_keeps_one_number_and_says_so()
    {
        var plan = Plan(2, 2, 42.5, 42.1, 84.9);
        Assert.Equal(["S02E02", "S02E03", "S02E04"], plan.Notes!.Episodes.Select(e => e.Code));
        Assert.Contains(plan.Notes.Flags, f => f.Contains("type both numbers: 4-5", StringComparison.Ordinal));
        Assert.True(plan.Job!.HoldForReview);
    }

    [Theory]
    [InlineData("The Fisher King (1)", "The Fisher King (2)", true)]
    [InlineData("Exit Wounds, Part 1", "Exit Wounds: Part 2", true)]
    [InlineData("Aliens - Part One", "Aliens - Part Two", true)]
    [InlineData("The Fisher King (1)", "P911", false)]
    [InlineData("P911", "P912", false)]
    [InlineData("Rocky I", "Rocky II", false)]
    public void A_pair_is_told_by_its_names(string first, string second, bool pair) =>
        Assert.Equal(pair, EpisodeSlot.ArePair(new EpisodeSlot(1, 1, first), new EpisodeSlot(1, 2, second)));

    [Fact]
    public void Codes_of_two_episodes_are_read_back()
    {
        var slot = DiscOrder.ParseCode("S04E25-E26")!;
        Assert.Equal((4, 25, 26, "S04E25-E26"), (slot.Season, slot.Episode, slot.End, slot.Code));
        Assert.Equal((5, 1), Guide().NextAfter(slot));
        Assert.Equal(["S04E25", "S04E26"], slot.Parts().Select(p => p.Code));
    }

    [Fact]
    public void The_next_disc_follows_the_highest_number_of_a_disc_stored_out_of_order()
    {
        // Criminal Minds season 2, disc 1, as Clark's disc has it.
        var (first, last) = EpisodeSlot.Ends([new(2, 2), new(2, 4), new(2, 1), new(2, 3)]);
        Assert.Equal((1, 4), (first!.Episode, last!.Episode));
        var start = DiscOrder.StartFor("CM_S2_D2", (2, 4), false, [new NumberedDisc("CM_S2_D1", first, last), new NumberedDisc("CM_S2_D3", new(2, 9), new(2, 12))], null, Guide());
        Assert.Equal((2, 5), (start.Season, start.Episode));
    }
}
