using Rewind.Core.Library;

namespace Rewind.Core.Tests;

public class LibraryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rewind-lib-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Touch(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }

    [Fact]
    public void Scan_recognises_movies_extras_and_episodes_and_skips_partial_rips()
    {
        Touch("Movies", "Inception (2010)", "Inception (2010).mkv");
        Touch("Movies", "Inception (2010)", "featurettes", "Dreams.mkv");
        Touch("Movies", "Inception (2010)", "notes.txt");
        Touch("Movies", ".rewind-partial", "Half.mkv");
        Touch("Shows", "Firefly (2002)", "Season 01", "Firefly S01E02.mkv");
        Touch("Shows", "Firefly (2002)", "Season 01", "Firefly S01E01.mkv");
        Touch("Shows", "Firefly (2002)", "extras", "Gag reel.mkv");

        var items = LibraryScanner.Scan(Path.Combine(_root, "Movies"), Path.Combine(_root, "Shows"), TestContext.Current.CancellationToken);

        Assert.Equal(
            ["Inception (2010)", "Inception (2010) · featurettes · Dreams", "Firefly S01E01", "Firefly S01E02", "Firefly (2002) · extras · Gag reel"],
            items.Select(i => i.DisplayName));
        var movie = items[0];
        Assert.Equal(LibraryItemKind.Movie, movie.Kind);
        Assert.Equal("Inception", movie.Title);
        Assert.Equal(2010, movie.Year);
        Assert.Equal("Firefly", items[2].Series);
    }

    [Fact]
    public void Scan_recognises_episodes_named_title_then_code()
    {
        Touch("Shows", "Doctor Who (2005) [imdbid-tt0436992]", "Season 01", "RoseS01E01.mkv");
        Touch("Shows", "Doctor Who (2005) [imdbid-tt0436992]", "Season 00", "TheChristmasInvasionS00E02.mkv");

        var items = LibraryScanner.Scan("", Path.Combine(_root, "Shows"), TestContext.Current.CancellationToken);

        Assert.All(items, i => Assert.Equal(LibraryItemKind.Episode, i.Kind));
        Assert.Equal(["Doctor Who S00E02", "Doctor Who S01E01"], items.Select(i => i.DisplayName));
    }

    [Fact]
    public void Group_puts_a_series_and_a_movie_with_its_extras_on_one_cover_each()
    {
        Touch("Movies", "Inception (2010)", "Inception (2010).mkv");
        Touch("Movies", "Inception (2010)", "featurettes", "Dreams.mkv");
        Touch("Movies", "Home video.mkv");
        Touch("Shows", "Doctor Who (2005) [imdbid-tt0436992]", "Season 01", "TheEndoftheWorldS01E02.mkv");
        Touch("Shows", "Doctor Who (2005) [imdbid-tt0436992]", "Season 01", "RoseS01E01.mkv");

        var titles = LibraryTitle.Group(LibraryScanner.Scan(
            Path.Combine(_root, "Movies"), Path.Combine(_root, "Shows"), TestContext.Current.CancellationToken));

        Assert.Equal([("Home video", null, false, 1), ("Inception", 2010, false, 2), ("Doctor Who", 2005, true, 2)],
            titles.Select(t => (t.Name, t.Year, t.IsShow, t.Files.Count)));
        Assert.Equal(LibraryItemKind.Movie, titles[1].Files[0].Kind);
        Assert.Equal(1, titles[2].Files[0].Episode);
        Assert.Equal(2, titles[2].EpisodeCount);
    }

    [Fact]
    public void Missing_roots_give_an_empty_library()
    {
        Assert.Empty(LibraryScanner.Scan(Path.Combine(_root, "nope"), "", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("Inception (2010)", "Inception", 2010)]
    [InlineData("Inception (2010) [imdbid-tt1375666]", "Inception", 2010)]
    [InlineData("Home Movies", "Home Movies", null)]
    public void SplitYear_reads_the_year(string name, string title, int? year)
    {
        Assert.Equal((title, year), LibraryScanner.SplitYear(name));
    }

    [Theory]
    [InlineData("RoseS01E01", "Doctor Who", "Rose")]
    [InlineData("Doctor Who S01E01 Rose", "Doctor Who", "Rose")]
    [InlineData("Doctor Who (2005) S01E01 - Rose", "Doctor Who", "Rose")]
    [InlineData("Doctor Who S01E01", "Doctor Who", null)]
    [InlineData("S01E01", "Doctor Who", null)]
    public void Episode_names_come_from_the_file_name(string file, string series, string? name)
    {
        var item = new LibraryItem($"/x/{file}.mkv", LibraryItemKind.Episode, file, null, series, 1, 1, null, 0, default);
        Assert.Equal(name, item.EpisodeName);
    }

    [Fact]
    public void Ffprobe_json_gives_a_summary()
    {
        var details = MediaProbe.Parse("""
            {"streams":[
              {"codec_type":"video","codec_name":"h264","width":1920,"height":1080},
              {"codec_type":"video","codec_name":"mjpeg","width":600,"height":800,"disposition":{"attached_pic":1}},
              {"codec_type":"audio","tags":{"language":"eng"}},
              {"codec_type":"audio","tags":{"language":"eng"}},
              {"codec_type":"audio","tags":{"language":"fre"}},
              {"codec_type":"subtitle","tags":{"language":"eng"}}],
             "chapters":[{},{},{}],
             "format":{"duration":"6730.250000"}}
            """);
        Assert.NotNull(details);
        Assert.Equal("1:52:10 · 1920×1080 h264 · audio eng, fre · subs eng · 3 chapters", details.Summary);
        Assert.Null(MediaProbe.Parse("not json"));
    }
}
