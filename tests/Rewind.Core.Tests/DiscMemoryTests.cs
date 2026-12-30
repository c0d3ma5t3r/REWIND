using Rewind.Core.Discs;
using Rewind.Core.Metadata;
using Rewind.Core.Naming;
using Rewind.Core.Ripping;

namespace Rewind.Core.Tests;

/// <summary>A disc ripped again (files deleted, swapped back in, read again later) gets the episodes it was saved as.</summary>
public class DiscMemoryTests : IDisposable
{
    private static readonly EpisodeGuide Guide =
        new(TvMazeClient.ParseEpisodes(string.Join('\n', FakeProcessRunner.Fixture("tvmaze-doctor-who-episodes.json"))));

    private static DiscInfo Disc() =>
        Rewind.Core.Ripping.MakeMkv.MakeMkvInfoParser.Parse(FakeProcessRunner.Fixture("makemkv-info-dvd-tv-span.txt"));

    private readonly string _dir = Directory.CreateTempSubdirectory("rewind-memory").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static AutoRipPlan Plan(int season, int episode, RememberedNumbers? remembered = null, string? doubt = null, string series = "Doctor Who") =>
        AutoRipPlanner.Plan("/dev/sr0", Disc(),
            new AutoRipSettings(LibraryKind.TvShow, "/lib/Movies", "/lib/Shows", Show: new BatchShow(new SeriesName(series, 2005), season, episode, Guide))
            {
                OrderDoubt = doubt,
                Remembered = remembered,
            },
            EpisodeFileStyle.TitleThenCode, saveClearMatches: true);

    [Fact]
    public void A_saved_disc_is_remembered_across_restarts()
    {
        var path = Path.Combine(_dir, "ripped-discs.json");
        var disc = Disc();
        var first = Plan(1, 13);
        var history = new RipHistory(path);
        history.Add(disc, "job1");
        history.Saved("job1", ["/lib/Shows/a.mkv"], ["/lib/Shows"], RememberedNumbers.Of(first.Notes));

        var again = new RipHistory(path);
        var numbers = again.NumbersFor(disc);
        Assert.NotNull(numbers);
        Assert.Equal(first.Notes!.Episodes.Select(e => e.Code), numbers.Episodes.Select(e => e.Code));
        Assert.Contains(again.SavedDiscs(), d => d.Label == disc.DisplayName);

        // Read again, then discarded: the saved names stay remembered.
        again.Add(disc, "job2");
        again.Forget("job2");
        Assert.NotNull(again.NumbersFor(disc));
    }

    [Fact]
    public void A_disc_read_again_gets_its_saved_episodes_wherever_numbering_is()
    {
        var saved = Plan(1, 13);
        var remembered = RememberedNumbers.Of(saved.Notes)!;

        // The session has moved on to series 3 and doubts the order: the disc still is what it was saved as.
        var again = Plan(3, 5, remembered, DiscOrder.DoubtPrefix + "disc 2 hasn't been read.");
        Assert.True(again.Remembered);
        Assert.Equal(saved.Notes!.Episodes.Select(e => e.Code), again.Notes!.Episodes.Select(e => e.Code));
        Assert.DoesNotContain(again.Notes.Flags, DiscOrder.IsDoubt);
        Assert.Equal((2, 4), (again.NextSeason, again.NextEpisode));
    }

    [Fact]
    public void Remembered_episodes_of_another_show_are_not_used()
    {
        var remembered = RememberedNumbers.Of(Plan(1, 13).Notes)!;
        var other = Plan(1, 1, remembered, series: "Torchwood");
        Assert.False(other.Remembered);
        Assert.Equal("S01E01", other.Notes!.Episodes[0].Code);
    }

    [Fact]
    public void Remembered_episodes_are_not_typed_by_hand_so_subtitles_can_still_correct_them()
    {
        var again = Plan(3, 5, RememberedNumbers.Of(Plan(1, 13).Notes));
        Assert.All(again.Notes!.Typed, t => Assert.Equal(TypedByHand.None, t));
    }
}
