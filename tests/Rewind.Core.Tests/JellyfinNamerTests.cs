using Rewind.Core.Naming;

namespace Rewind.Core.Tests;

public class JellyfinNamerTests
{
    private const string Movies = "/mnt/nas/Movies";
    private const string Shows = "/mnt/nas/Shows";

    [Fact]
    public void Movie() =>
        Assert.Equal("/mnt/nas/Movies/Movie Name (2010)/Movie Name (2010).mkv",
            JellyfinNamer.MoviePath(Movies, new MovieName("Movie Name", 2010)));

    [Fact]
    public void Movie_with_imdb_id() =>
        Assert.Equal("/mnt/nas/Movies/Movie Name (2010) [imdbid-tt0000000]/Movie Name (2010) [imdbid-tt0000000].mkv",
            JellyfinNamer.MoviePath(Movies, new MovieName("Movie Name", 2010, "tt0000000")));

    [Fact]
    public void Movie_second_version() =>
        Assert.Equal("/mnt/nas/Movies/Movie Name (2010)/Movie Name (2010) - Directors Cut.mkv",
            JellyfinNamer.MoviePath(Movies, new MovieName("Movie Name", 2010, Edition: "Directors Cut")));

    [Theory]
    [InlineData(ExtraKind.Featurettes, "featurettes")]
    [InlineData(ExtraKind.DeletedScenes, "deleted scenes")]
    [InlineData(ExtraKind.BehindTheScenes, "behind the scenes")]
    [InlineData(ExtraKind.Trailers, "trailers")]
    [InlineData(ExtraKind.Extras, "extras")]
    public void Movie_extras(ExtraKind kind, string folder) =>
        Assert.Equal($"/mnt/nas/Movies/Movie Name (2010)/{folder}/Making Of.mkv",
            JellyfinNamer.MovieExtraPath(Movies, new MovieName("Movie Name", 2010), kind, "Making Of"));

    [Fact]
    public void Episode() =>
        Assert.Equal("/mnt/nas/Shows/Series Name (2018)/Season 01/Series Name S01E01.mkv",
            JellyfinNamer.EpisodePath(Shows, new SeriesName("Series Name", 2018), 1, 1));

    [Fact]
    public void Two_episodes_in_one_title() =>
        Assert.Equal("/mnt/nas/Shows/Series Name (2018)/Season 01/Series Name S01E01-E02.mkv",
            JellyfinNamer.EpisodePath(Shows, new SeriesName("Series Name", 2018), 1, 1, 2));

    [Fact]
    public void Specials_go_in_season_00() =>
        Assert.Equal("/mnt/nas/Shows/Series Name (2018)/Season 00/Holiday Special.mkv",
            JellyfinNamer.SpecialPath(Shows, new SeriesName("Series Name", 2018), "Holiday Special"));

    [Fact]
    public void Season_folders_are_zero_padded() => Assert.Equal("Season 12", JellyfinNamer.SeasonFolder(12));

    [Theory]
    [InlineData("Mission: Impossible", "Mission - Impossible")]
    [InlineData("AC/DC Live", "AC - DC Live")]
    [InlineData("What?  Really*  ", "What Really")]
    [InlineData("Trailing dots...", "Trailing dots")]
    [InlineData("   ", "Untitled")]
    public void Cleans_names_for_nas_shares(string input, string expected) =>
        Assert.Equal(expected, JellyfinNamer.Clean(input));

    [Theory]
    [InlineData("THE_BIG_MOVIE_2010", "The Big Movie")]
    [InlineData("SAMPLE_FEATURE", "Sample Feature")]
    [InlineData("MOVIE_BD", "Movie")]
    [InlineData(null, "")]
    public void Starts_titles_from_disc_labels(string? label, string expected) =>
        Assert.Equal(expected, JellyfinNamer.TitleFromLabel(label));
}
