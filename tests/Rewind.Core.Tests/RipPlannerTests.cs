using Rewind.Core.Discs;
using Rewind.Core.Naming;
using Rewind.Core.Ripping;

namespace Rewind.Core.Tests;

public class RipPlannerTests
{
    private static TitleInfo T(int id, int minutes, long size = 1000) =>
        new(id, null, TimeSpan.FromMinutes(minutes), size, 0, null, null, []);

    [Fact]
    public void Movie_main_title_and_extras()
    {
        var plan = RipPlanner.Plan(new RipRequest
        {
            Kind = LibraryKind.Movie,
            Root = "/m",
            Titles = [T(2, 20), T(0, 148)],
            Movie = new MovieName("Sample Feature", 2010),
        });

        Assert.Equal(
            ["/m/Sample Feature (2010)/Sample Feature (2010).mkv", "/m/Sample Feature (2010)/extras/Title 02.mkv"],
            plan.Select(p => p.TargetPath));
    }

    [Fact]
    public void Tv_titles_are_numbered_in_disc_order_from_the_first_episode()
    {
        var plan = RipPlanner.Plan(new RipRequest
        {
            Kind = LibraryKind.TvShow,
            Root = "/s",
            Titles = [T(5, 44), T(3, 45), T(4, 43)],
            Series = new SeriesName("Series Name", 2018),
            Season = 2,
            FirstEpisode = 7,
        });

        Assert.Equal(
            [
                "/s/Series Name (2018)/Season 02/Series Name S02E07.mkv",
                "/s/Series Name (2018)/Season 02/Series Name S02E08.mkv",
                "/s/Series Name (2018)/Season 02/Series Name S02E09.mkv",
            ],
            plan.Select(p => p.TargetPath));
        Assert.Equal([3, 4, 5], plan.Select(p => p.Title.Id));
    }

    [Fact]
    public void Track_preferences_keep_preferred_languages_and_drop_commentary()
    {
        var langs = new[] { "eng" };
        TrackInfo A(string lang, TrackFlags f = TrackFlags.None) => new(1, TrackType.Audio, lang, null, null, null, null, null, f);
        Assert.True(TrackPreferences.IsPreferred(A("eng"), langs, false));
        Assert.False(TrackPreferences.IsPreferred(A("fra"), langs, false));
        Assert.False(TrackPreferences.IsPreferred(A("eng", TrackFlags.DirectorsComments), langs, false));
        Assert.True(TrackPreferences.IsPreferred(A("eng", TrackFlags.DirectorsComments), langs, true));
    }

    [Fact]
    public void Selection_rule_puts_languages_in_place_of_favlang() =>
        Assert.Equal("-sel:all,+sel:(eng|jpn|nolang|single),-sel:(havemulti|havecore),-sel:mvcvideo,-sel:special,=100:all,-10:favlang",
            TrackPreferences.ToMakeMkvSelectionRule(["eng", "jpn", "bogus!"], includeCommentary: false));
}
