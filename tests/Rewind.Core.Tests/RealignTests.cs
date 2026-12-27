using Rewind.Core.Metadata;
using Rewind.Core.Naming;
using Rewind.Core.Ripping;
using Rewind.Core.Subtitles;

namespace Rewind.Core.Tests;

/// <summary>Re-check on the review list: a disc's rows lined up with TVmaze again after a correction.</summary>
public class RealignTests
{
    // Two seasons of three, with a 60-minute special between them.
    private static readonly EpisodeGuide Guide = new(
    [
        new(1, 1, "One", 45), new(1, 2, "Two", 45), new(1, 3, "Three", 45),
        new(1, null, "Christmas", 60, true),
        new(2, 1, "Four", 45), new(2, 2, "Five", 45), new(2, 3, "Six", 45),
    ]);

    private static EpisodeRow Row(int season, int episode, string? title = null, bool isFixed = false, bool keepTitle = false, int minutes = 44) =>
        new(new EpisodeSlot(season, episode, title), TimeSpan.FromMinutes(minutes), isFixed, keepTitle);

    private static string[] Lined(params EpisodeRow[] rows) =>
        Guide.Realign(rows).Select(m => $"{m.Slot.Code} {m.Slot.Title}".TrimEnd()).ToArray();

    [Fact]
    public void Rows_follow_a_corrected_first_episode_and_take_its_titles() =>
        Assert.Equal(["S01E02 Two", "S01E03 Three", "S02E01 Four"],
            Lined(Row(1, 2, "One", isFixed: true), Row(1, 2, "Two"), Row(1, 3, "Three")));

    [Fact]
    public void A_correction_in_the_middle_moves_only_the_rows_after_it() =>
        Assert.Equal(["S01E01 One", "S01E02 Two", "S02E01 Four", "S02E02 Five"],
            Lined(Row(1, 1), Row(1, 2), Row(2, 1, "Three", isFixed: true), Row(1, 3, "wrong")));

    [Fact]
    public void Fixed_rows_after_a_correction_stay() =>
        Assert.Equal(["S01E02 Two", "S01E03 Three", "S01E01 One"],
            Lined(Row(1, 2, isFixed: true), Row(1, 2), Row(1, 1, "One", isFixed: true)));

    [Fact]
    public void A_special_is_placed_by_length_and_the_season_goes_on_after_it() =>
        Assert.Equal(["S01E03 Three", "S00E01 Christmas", "S02E01 Four"], Lined(Row(1, 3), Row(2, 1, minutes: 60), Row(2, 2)));

    [Fact]
    public void Specials_are_found_by_title_and_keep_a_number_given_by_hand() =>
        Assert.Equal(["S00E07 Christmas", "S02E01 Four"], Lined(Row(0, 7, "Christmas", isFixed: true, minutes: 60), Row(1, 1)));

    [Fact]
    public void A_special_the_guide_does_not_have_stays_and_the_next_row_starts_the_count() =>
        Assert.Equal(["S00E09 Bonus", "S02E01 Four", "S02E02 Five"], Lined(Row(0, 9, "Bonus", isFixed: true), Row(2, 1), Row(1, 1)));

    [Fact]
    public void A_typed_title_stays_while_its_number_does()
    {
        Assert.Equal(["S01E01 My title", "S01E02 Two"], Lined(Row(1, 1, "My title", keepTitle: true), Row(1, 2, "old")));
        Assert.Equal(["S01E02 Two", "S01E03 Three"], Lined(Row(1, 2, "old", isFixed: true), Row(1, 2, "My title", keepTitle: true)));
    }

    [Fact]
    public void Numbers_past_the_guide_roll_over_unless_typed()
    {
        Assert.Equal(["S02E01 Four", "S02E02 Five"], Lined(Row(1, 4), Row(1, 5)));
        Assert.Equal(["S01E04", "S01E05"], Lined(Row(1, 4, "old", isFixed: true), Row(1, 1, "old")));
        Assert.Equal(["S02E03 Six", "S02E04", "S02E05"], Lined(Row(2, 3), Row(2, 1), Row(2, 1)));
    }

    private static readonly ReviewNotes Notes = new()
    {
        Kind = LibraryKind.TvShow,
        DiscLabel = "MY_SHOW_D1",
        SeriesTitle = "My Show",
        Episodes = [new(1, 1, "One"), new(1, 3, "Three"), new(1, 3, "Three")],
        Typed = [TypedByHand.None, TypedByHand.None, TypedByHand.None],
        SubtitleChecks = [new(), new() { Match = new(1, 3, "Three"), Score = 0.9 }, new()],
        LookedUpSeries = "My Show",
        Flags = ["One long title (2:12:00) split", "S01E09 isn't on TVmaze. Check the season and episode numbers."],
    };

    private static ReviewNotes Realign(ReviewNotes notes) =>
        AutoRipPlanner.Realign(notes, Guide, Enumerable.Repeat(TimeSpan.FromMinutes(44), notes.Episodes.Count).ToList(), []);

    [Fact]
    public void Episodes_confirmed_by_subtitles_are_certain_and_settled_doubts_go()
    {
        var after = Realign(Notes);
        Assert.Equal(["S01E01", "S01E03", "S02E01"], after.Episodes.Select(e => e.Code));
        Assert.Equal(["One long title (2:12:00) split"], after.Flags);
        Assert.Equal(3, after.SubtitleChecks.Count);
    }

    [Fact]
    public void Another_series_drops_what_the_subtitles_said_and_checks_the_label_again()
    {
        var after = Realign(Notes with { SeriesTitle = "Something Else" });
        Assert.Equal(["S01E01", "S01E02", "S01E03"], after.Episodes.Select(e => e.Code));
        Assert.Empty(after.SubtitleChecks);
        Assert.True(after.ShowInDoubt);
        Assert.Contains(after.Flags, f => f.Contains("doesn't look like Something Else"));
        Assert.Equal("Something Else", after.LookedUpSeries);
    }

    [Fact]
    public void What_was_typed_survives_a_restart()
    {
        var notes = Notes with { Typed = [TypedByHand.Number | TypedByHand.Title, TypedByHand.None, TypedByHand.Title] };
        Assert.Equal(notes.Typed, ReviewNotes.FromJson(notes.ToJson())!.Typed);
    }
}
