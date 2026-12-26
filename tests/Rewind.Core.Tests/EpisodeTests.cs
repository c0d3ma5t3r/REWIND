using System.Net;
using Rewind.Core.Discs;
using Rewind.Core.Metadata;
using Rewind.Core.Naming;
using Rewind.Core.Processes;
using Rewind.Core.Ripping;

namespace Rewind.Core.Tests;

public class EpisodeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rewind-episodes-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static TitleInfo T(int id, double minutes, long size = 1000, int chapters = 6) =>
        new(id, null, TimeSpan.FromMinutes(minutes), size + id, chapters, null, null, []);

    // ---- Naming ----

    [Fact]
    public void Clarks_example_names_episodes_title_then_code_in_an_imdbid_folder()
    {
        var series = new SeriesName("Dr Who", ImdbId: "tt12345");
        Assert.Equal("/s/Dr Who [imdbid-tt12345]/Season 01/RoseS01E01.mkv",
            JellyfinNamer.EpisodePath("/s", series, 1, 1, episodeTitle: "Rose"));
        Assert.Equal("/s/Dr Who [imdbid-tt12345]/Season 01/TheDoctorS01E02.mkv",
            JellyfinNamer.EpisodePath("/s", series, 1, 2, episodeTitle: "The Doctor"));
    }

    [Fact]
    public void Jellyfin_documented_style_puts_series_code_then_title()
    {
        Assert.Equal("/s/Doctor Who (2005)/Season 01/Doctor Who S01E06 Dalek.mkv",
            JellyfinNamer.EpisodePath("/s", new SeriesName("Doctor Who", 2005), 1, 6, episodeTitle: "Dalek",
                style: EpisodeFileStyle.SeriesCodeTitle));
    }

    [Theory]
    [InlineData("The Doctor's Wife", "TheDoctorsWife")]
    [InlineData("Aliens of London (1)", "AliensofLondon1")]
    [InlineData("Café: Ñandú", "CaféÑandú")]
    [InlineData("S02E03", "")]
    [InlineData("  ", "")]
    public void Compact_keeps_letters_and_digits(string title, string expected) =>
        Assert.Equal(expected, JellyfinNamer.Compact(title));

    [Fact]
    public void Missing_title_falls_back_to_series_name_and_code() =>
        Assert.Equal("/s/Show/Season 00/Show S00E02.mkv", JellyfinNamer.EpisodePath("/s", new SeriesName("Show"), 0, 2));

    /// <summary>Jellyfin's first episode expression, from Emby.Naming NamingOptions.</summary>
    [Theory]
    [InlineData("/s/Dr Who [imdbid-tt12345]/Season 01/RoseS01E01.mkv", 1, 1)]
    [InlineData("/s/Dr Who [imdbid-tt12345]/Season 01/TheDoctorsWifeS06E04.mkv", 6, 4)]
    [InlineData("/s/Doctor Who (2005)/Season 01/Doctor Who S01E06 Dalek.mkv", 1, 6)]
    public void Jellyfin_parses_season_and_episode(string path, int season, int episode)
    {
        var m = System.Text.RegularExpressions.Regex.Match(path,
            @".*(\\|\/)(?<seriesname>((?![Ss]([0-9]+)[][ ._-]*[Ee]([0-9]+))[^\\\/])*)?[Ss](?<seasonnumber>[0-9]+)[][ ._-]*[Ee](?<epnumber>[0-9]+)([^\\/]*)$");
        Assert.True(m.Success);
        Assert.Equal(season, int.Parse(m.Groups["seasonnumber"].Value));
        Assert.Equal(episode, int.Parse(m.Groups["epnumber"].Value));
    }

    // ---- Detection ----

    [Fact]
    public void Separate_titles_skip_play_all_menus_and_duplicates()
    {
        var titles = new[]
        {
            T(0, 177.5),            // play all: the four episodes together
            T(1, 44), T(2, 45), T(3, 43.5), T(4, 45),
            new TitleInfo(5, null, TimeSpan.FromMinutes(44), 1001, 6, null, null, []), // same as title 1
            T(6, 2),                // menu
            T(7, 12),               // a short extra
        };

        var guess = EpisodeDetector.Detect(titles);

        Assert.Equal(EpisodeLayout.SeparateTitles, guess.Layout);
        Assert.Equal([1, 2, 3, 4], guess.Episodes.Select(t => t.Id));
        Assert.Equal([0], guess.PlayAll.Select(t => t.Id));
    }

    private static TitleInfo Hms(int id, string length) =>
        new(id, null, TimeSpan.Parse(length, System.Globalization.CultureInfo.InvariantCulture), 1000 + id, 6, null, null, []);

    [Fact]
    public void A_feature_length_episode_is_kept_when_play_all_includes_it()
    {
        // Doctor Who series 8, disc 1 (DR_WHO_COMPLETE_SERIES_2018_D23): title 0 is Deep Breath.
        var guess = EpisodeDetector.Detect(
            [Hms(0, "1:16:43"), Hms(1, "0:47:07"), Hms(2, "0:46:34"), Hms(3, "0:48:07"), Hms(4, "3:38:31")]);

        Assert.Equal([0, 1, 2, 3], guess.Episodes.Select(t => t.Id));
        Assert.Equal([4], guess.PlayAll.Select(t => t.Id));
        Assert.True(AutoRipPlanner.LooksLikeTv(guess));
    }

    [Fact]
    public void An_episode_as_long_as_two_others_is_not_play_all()
    {
        var guess = EpisodeDetector.Detect([T(0, 90), T(1, 45), T(2, 45.5), T(3, 44.5), T(4, 225)]);

        Assert.Equal([0, 1, 2, 3], guess.Episodes.Select(t => t.Id));
        Assert.Equal([4], guess.PlayAll.Select(t => t.Id));
    }

    [Fact]
    public void A_long_extra_that_play_all_leaves_out_is_not_an_episode()
    {
        var guess = EpisodeDetector.Detect([T(0, 80), T(1, 45), T(2, 46), T(3, 44), T(4, 135)]);

        Assert.Equal([1, 2, 3], guess.Episodes.Select(t => t.Id));
        Assert.Equal([4], guess.PlayAll.Select(t => t.Id));
    }

    [Fact]
    public void Scanned_tv_dvd_finds_its_four_episodes()
    {
        var disc = Rewind.Core.Ripping.MakeMkv.MakeMkvInfoParser.Parse(FakeProcessRunner.Fixture("makemkv-info-dvd-tv.txt"));
        var guess = EpisodeDetector.Detect(disc.Titles);
        Assert.Equal([1, 2, 3, 4], guess.Episodes.Select(t => t.Id));
        Assert.Equal([0], guess.PlayAll.Select(t => t.Id));
    }

    [Fact]
    public void One_long_title_with_chapters_is_offered_for_splitting()
    {
        var guess = EpisodeDetector.Detect([T(0, 132, chapters: 18), T(1, 3)]);

        Assert.Equal(EpisodeLayout.OneTitle, guess.Layout);
        Assert.Equal(0, guess.Episodes.Single().Id);
        Assert.Equal(3, guess.SuggestedSplit);
    }

    [Fact]
    public void Suggested_count_follows_common_episode_lengths()
    {
        Assert.Equal(2, EpisodeDetector.SuggestSplit(T(0, 46, chapters: 8)));
        Assert.Equal(4, EpisodeDetector.SuggestSplit(T(0, 178, chapters: 24)));
        // Never more episodes than chapters.
        Assert.Equal(3, EpisodeDetector.SuggestSplit(T(0, 178, chapters: 3)));
    }

    [Fact]
    public void A_movie_is_not_episodes() =>
        Assert.Equal(EpisodeLayout.None, EpisodeDetector.Detect([T(0, 121, chapters: 2), T(1, 9)]).Layout);

    // ---- Planning ----

    [Fact]
    public void Planner_names_episodes_with_titles_and_splits_one_title()
    {
        var plan = RipPlanner.Plan(new RipRequest
        {
            Kind = LibraryKind.TvShow,
            Root = "/s",
            Titles = [T(0, 132)],
            Series = new SeriesName("Dr Who", ImdbId: "tt12345"),
            Season = 1,
            FirstEpisode = 1,
            EpisodeTitles = new Dictionary<int, string> { [1] = "Rose", [2] = "The End of the World" },
            SplitInto = 3,
        });

        var p = Assert.Single(plan);
        Assert.Equal(
            [
                "/s/Dr Who [imdbid-tt12345]/Season 01/RoseS01E01.mkv",
                "/s/Dr Who [imdbid-tt12345]/Season 01/TheEndoftheWorldS01E02.mkv",
                "/s/Dr Who [imdbid-tt12345]/Season 01/Dr Who S01E03.mkv",
            ],
            p.AllTargets);
    }

    // ---- Splitting ----

    [Fact]
    public void Split_points_are_the_chapters_nearest_equal_shares()
    {
        // 4 episodes of 6 chapters, each a little over 22 minutes.
        var starts = Enumerable.Range(0, 24).Select(i => TimeSpan.FromMinutes(i / 6 * 22.3 + i % 6 * 3.5)).ToList();
        Assert.Equal([7, 13, 19], MkvSplitter.ChooseSplitChapters(starts, TimeSpan.FromMinutes(89.2), 4));
    }

    [Fact]
    public void Split_needs_enough_chapters()
    {
        Assert.Null(MkvSplitter.ChooseSplitChapters([TimeSpan.Zero, TimeSpan.FromMinutes(40)], TimeSpan.FromMinutes(80), 3));
        // Chapters bunched at the start still give distinct, ordered cuts.
        var bunched = new[] { 0, 1, 2, 3 }.Select(m => TimeSpan.FromMinutes(m)).ToList();
        Assert.Equal([2, 3, 4], MkvSplitter.ChooseSplitChapters(bunched, TimeSpan.FromMinutes(100), 4));
    }

    [Fact]
    public void Parses_simple_chapters_and_mkvmerge_duration()
    {
        Assert.Equal([TimeSpan.Zero, new TimeSpan(0, 0, 22, 1, 500)],
            MkvSplitter.ParseSimpleChapters("CHAPTER01=00:00:00.000\nCHAPTER01NAME=Chapter 01\nCHAPTER02=00:22:01.500\n"));
        Assert.Equal(TimeSpan.FromSeconds(90.5), MkvSplitter.ParseDuration("""{"container":{"properties":{"duration":90500000000}}}"""));
        Assert.Null(MkvSplitter.ParseDuration("not json"));
    }

    /// <summary>Real mkvmerge on a generated file with 6 chapters; skipped where MKVToolNix or ffmpeg is missing.</summary>
    [Fact]
    public async Task Mkvmerge_splits_a_real_file_at_chapters()
    {
        var runner = new ProcessRunner();
        var ffmpeg = runner.Resolve("ffmpeg");
        if (runner.Resolve("mkvmerge") is null || runner.Resolve("mkvextract") is null || ffmpeg is null)
            Assert.Skip("mkvmerge, mkvextract or ffmpeg is not installed.");
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_dir);
        var meta = Path.Combine(_dir, "chapters.ffmeta");
        await File.WriteAllTextAsync(meta, ";FFMETADATA1\n" + string.Concat(Enumerable.Range(0, 6).Select(i =>
            $"[CHAPTER]\nTIMEBASE=1/1000\nSTART={i * 2000}\nEND={(i + 1) * 2000}\ntitle=Chapter {i + 1}\n")), ct);
        var source = Path.Combine(_dir, "title.mkv");
        var made = await runner.RunAsync(new ProcessSpec(ffmpeg, "-v", "error", "-f", "lavfi", "-i", "testsrc=size=160x90:rate=10:duration=12",
            "-i", meta, "-map_metadata", "1", "-map_chapters", "1", "-c:v", "mpeg2video", "-g", "5", source), cancellationToken: ct);
        Assert.True(made.Succeeded, string.Join('\n', made.StdErr));

        var parts = await new MkvSplitter(runner).SplitAsync(source, 3, Path.Combine(_dir, "split"), ct);

        Assert.Equal(3, parts.Count);
        foreach (var part in parts)
        {
            var json = await runner.RunAsync(new ProcessSpec("mkvmerge", "-J", part), cancellationToken: ct);
            var length = MkvSplitter.ParseDuration(string.Join('\n', json.StdOut));
            Assert.InRange(length!.Value.TotalSeconds, 3.5, 4.5);
        }
    }

    // ---- TVmaze ----

    [Fact]
    public void Parses_tvmaze_show_and_episodes_with_specials_in_season_zero()
    {
        var show = TvMazeClient.ParseShow("""{"id":210,"url":"https://www.tvmaze.com/shows/210/doctor-who","name":"Doctor Who","premiered":"2005-03-26","externals":{"imdb":"tt0436992"}}""");
        Assert.Equal(new TvShow(210, "Doctor Who", 2005, "tt0436992", "https://www.tvmaze.com/shows/210/doctor-who"), show);

        var episodes = TvMazeClient.ParseEpisodes("""
            [{"season":1,"number":1,"type":"regular","name":"Rose"},
             {"season":1,"number":2,"type":"regular","name":"The End of the World"},
             {"season":1,"number":null,"type":"significant_special","name":"Born Again"},
             {"season":2,"number":null,"type":"insignificant_special","name":"Attack of the Graske"}]
            """);
        Assert.Equal(new Dictionary<int, string> { [1] = "Rose", [2] = "The End of the World" }, TvMazeClient.SeasonTitles(episodes, 1));
        Assert.Equal(new Dictionary<int, string> { [1] = "Born Again", [2] = "Attack of the Graske" }, TvMazeClient.SeasonTitles(episodes, 0));
    }

    [Fact]
    public async Task Tvmaze_lookup_tries_imdb_then_name()
    {
        var asked = new List<string>();
        using var http = new HttpClient(new Handler(req =>
        {
            asked.Add(req.RequestUri!.PathAndQuery);
            return req.RequestUri.AbsolutePath switch
            {
                "/lookup/shows" => new HttpResponseMessage(HttpStatusCode.NotFound),
                "/singlesearch/shows" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"id":7,"name":"Show","premiered":null}""") },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }));

        var show = await new TvMazeClient(http).FindShowAsync("Show", "tt0000001", TestContext.Current.CancellationToken);

        Assert.Equal(7, show?.Id);
        Assert.Equal(["/lookup/shows?imdb=tt0000001", "/singlesearch/shows?q=Show"], asked);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
