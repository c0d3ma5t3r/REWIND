using System.Net;
using System.Text.Json;
using Rewind.Core.Discs;
using Rewind.Core.Metadata;
using Rewind.Core.Naming;
using Rewind.Core.Processes;
using Rewind.Core.Ripping;
using Rewind.Core.Subtitles;

namespace Rewind.Core.Tests;

public sealed class SubtitleTests : IDisposable
{
    private static readonly SeriesName Show = new("Doctor Who", 2005, "tt0436992");
    private readonly string _dir = Directory.CreateTempSubdirectory("rewind-subs-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static EpisodeSlot E(int season, int episode, string? title = null) => new(season, episode, title);

    /// <summary>Made-up dialogue, different for each seed, with everyday words among the rest.</summary>
    private static List<string> Dialogue(int seed, int cues = 200)
    {
        string[] common = ["the", "a", "you", "I", "is", "it", "to", "and", "of", "we", "that", "what"];
        var random = new Random(seed);
        return Enumerable.Range(0, cues).Select(_ => string.Join(' ', Enumerable.Range(0, 8).Select(_ =>
            random.Next(2) == 0 ? common[random.Next(common.Length)] : "word" + (char)('a' + random.Next(26)) + (char)('a' + random.Next(26))))).ToList();
    }

    private static string Srt(IEnumerable<string> cues) =>
        string.Join("\n", cues.Select((c, i) => $"{i + 1}\n00:{i / 60:00}:{i % 60:00},000 --> 00:{i / 60:00}:{i % 60:00},900\n{c}\n"));

    [Fact]
    public void Srt_is_read_with_its_times()
    {
        var cues = SrtFile.Parse("\uFEFF1\r\n00:01:02,500 --> 00:01:04,000\r\n<i>Hello</i>\r\nthere\r\n\r\n2\r\n01:00:00.000 --> 01:00:01.000\r\nBye\r\n");
        Assert.Equal([new SubtitleCue(TimeSpan.FromSeconds(62.5), "<i>Hello</i>\nthere"), new SubtitleCue(TimeSpan.FromHours(1), "Bye")], cues);
    }

    [Fact]
    public void Dvd_and_bluray_pictures_decode_to_the_same_text_shapes()
    {
        // The same four subtitles in both formats; the DVD ones were made by FFmpeg's encoder.
        var pgs = PgsFile.Parse(File.ReadAllBytes(Fixture("subtitles.sup")));
        var dvd = new VobSubFile(File.ReadAllText(Fixture("subtitles.idx")), File.ReadAllBytes(Fixture("subtitles.sub")));
        Assert.Equal(4, pgs.Count);
        Assert.Equal(4, dvd.Entries.Count);
        for (var i = 0; i < 4; i++)
        {
            var a = pgs[i].Decode()!;
            var b = dvd.Decode(dvd.Entries[i].Offset)!;
            Assert.Equal(TimeSpan.FromSeconds(5 + 4 * i), pgs[i].Start);
            Assert.InRange(b.Width, a.Width - 1, a.Width + 1);
            var differ = 0;
            for (var y = 0; y < Math.Min(a.Height, b.Height); y++)
                for (var x = 0; x < Math.Min(a.Width, b.Width); x++)
                    if (a.Pixels[y * a.Width + x] > 100 != b.Pixels[y * b.Width + x] > 100) differ++;
            Assert.Contains(a.Pixels, p => p > 200);
            Assert.True(differ < a.Pixels.Length / 100, $"{differ} of {a.Pixels.Length} pixels differ");
        }
    }

    [Fact]
    public void Damaged_picture_files_give_nothing_instead_of_failing()
    {
        var sup = File.ReadAllBytes(Fixture("subtitles.sup"));
        var sub = File.ReadAllBytes(Fixture("subtitles.sub"));
        var random = new Random(1);
        for (var n = 0; n < 300; n++)
        {
            byte[] p = [.. sup[..random.Next(sup.Length)]], v = [.. sub[..random.Next(sub.Length)]];
            for (var k = 0; k < 20 && p.Length > 0 && v.Length > 0; k++)
            {
                p[random.Next(p.Length)] = (byte)random.Next(256);
                v[random.Next(v.Length)] = (byte)random.Next(256);
            }
            foreach (var picture in PgsFile.Parse(p)) picture.Decode();
            var dvd = new VobSubFile(File.ReadAllText(Fixture("subtitles.idx")), v);
            foreach (var entry in dvd.Entries) dvd.Decode(entry.Offset);
        }
    }

    [Fact]
    public void Words_drop_markup_and_sounds_and_even_out_lookalike_letters() =>
        Assert.Equal(DialogueMatcher.Words("Its BiII"), DialogueMatcher.Words("<i>It's</i> Bill! [door slams]"));

    [Fact]
    public void Speaker_names_are_not_dialogue() =>
        Assert.Equal(DialogueMatcher.Words("Run\nWhere to"), DialogueMatcher.Words("- DOCTOR: Run!\nCLARA OSWALD: Where to?"));

    [Fact]
    public void The_same_dialogue_scores_high_with_recognition_errors_and_another_low()
    {
        var spoken = Dialogue(1);
        var random = new Random(5);
        var read = spoken.Where((_, i) => i % 2 == 0).Select(c => string.Join(' ', c.Split(' ').Select(w => random.Next(8) == 0 ? w + "x" : w)));
        var disc = DialogueMatcher.RunsWithin(read);
        Assert.True(DialogueMatcher.Score(disc, DialogueMatcher.RunsAcross(spoken)) > 0.5);
        Assert.True(DialogueMatcher.Score(disc, DialogueMatcher.RunsAcross(Dialogue(2))) < 0.15);
    }

    [Fact]
    public void Unreadable_text_is_not_taken_for_dialogue()
    {
        Assert.True(DialogueMatcher.IsEnglishDialogue(Dialogue(1)));
        Assert.False(DialogueMatcher.IsEnglishDialogue(Enumerable.Repeat("eee oo SS> _ xq zzt wvv", 100)));
    }

    // The episode check, with made-up dialogue: seed 801 is S08E01, 802 is S08E02 and so on; 50 is the special.

    private static readonly EpisodeSlot Special = E(0, 5, "The Day of the Doctor");

    private static EpisodeGuide Guide() => new([
        new TvEpisode(7, 13, "The Name of the Doctor"), new TvEpisode(7, null, "The Day of the Doctor", 75, true),
        new TvEpisode(8, 1, "Deep Breath"), new TvEpisode(8, 2, "Into the Dalek"), new TvEpisode(8, 3, "Robot of Sherwood"),
        new TvEpisode(8, 4, "Listen"), new TvEpisode(8, 5, "Time Heist"),
    ]);

    private sealed class FakeReader(params int?[] seeds) : IDiscSubtitleReader
    {
        public Task<DiscDialogue> ReadAsync(string file, int parts, CancellationToken cancellationToken = default) =>
            Task.FromResult(seeds[int.Parse(file)] is { } seed ? new DiscDialogue([Dialogue(seed)]) : DiscDialogue.Failed("This title has no English subtitles to check."));
    }

    private sealed class FakeKnown(int limit = 100) : IKnownSubtitles
    {
        public List<string> Asked { get; } = [];
        public Dictionary<string, int> Misfiled { get; } = [];

        public Task<string?> GetAsync(SeriesName series, EpisodeSlot episode, int version = 0, CancellationToken cancellationToken = default)
        {
            if (Asked.Count >= limit) throw new SubtitleSourceException("used up");
            Asked.Add(episode.Code + (version > 0 ? "b" : ""));
            var seed = version == 0 && Misfiled.TryGetValue(episode.Code, out var wrong) ? wrong : episode.IsSpecial ? 50 : episode.Season * 100 + episode.Episode;
            return Task.FromResult<string?>(Srt(Dialogue(seed)));
        }
    }

    private static Task<IReadOnlyList<EpisodeCheck>> Check(FakeReader reader, FakeKnown known, params EpisodeSlot[] slots) =>
        new EpisodeChecker(reader, known).CheckAsync(Show, Guide(), slots.Select((s, i) => new EpisodeFile(i.ToString(), [s])).ToList(), cancellationToken: Ct);

    [Fact]
    public async Task Right_names_are_confirmed_with_one_download_each()
    {
        var known = new FakeKnown();
        EpisodeSlot[] slots = [E(8, 1, "Deep Breath"), E(8, 2, "Into the Dalek")];
        var checks = await Check(new FakeReader(801, 802), known, slots);
        Assert.All(checks.Zip(slots), c => Assert.Equal(EpisodeCheckState.Confirmed, c.First.StateFor(c.Second)));
        Assert.Equal(["S08E01", "S08E02"], known.Asked);
    }

    [Fact]
    public async Task Deep_Breath_named_as_the_special_is_found_next_to_it()
    {
        // The library numbers the special S00E05; TVmaze's guide, S00E01.
        var checks = await Check(new FakeReader(801, 802), new FakeKnown(), Special, E(8, 2, "Into the Dalek"));
        Assert.Equal(EpisodeCheckState.Mismatch, checks[0].StateFor(Special));
        Assert.Equal("S08E01", checks[0].Match!.Code);
        Assert.Equal(EpisodeCheckState.Confirmed, checks[0].StateFor(E(8, 1, "renamed")));
        Assert.Equal(EpisodeCheckState.Confirmed, checks[1].StateFor(E(8, 2)));
    }

    [Fact]
    public async Task Swapped_episodes_need_no_more_downloads()
    {
        var known = new FakeKnown();
        var checks = await Check(new FakeReader(803, 802), known, E(8, 2), E(8, 3));
        Assert.Equal(["S08E03", "S08E02"], checks.Select(c => c.Match!.Code));
        Assert.Equal(2, known.Asked.Count);
    }

    [Fact]
    public async Task Another_shows_disc_matches_nothing_and_downloads_little()
    {
        var known = new FakeKnown();
        var checks = await Check(new FakeReader(9001, 9002), known, E(8, 2), E(8, 3));
        Assert.All(checks, c => Assert.Null(c.Match));
        Assert.Equal(EpisodeCheckState.Mismatch, checks[0].StateFor(E(8, 2)));
        Assert.True(known.Asked.Count <= 2 + EpisodeChecker.MostExtra + 2, string.Join(' ', known.Asked));
    }

    [Fact]
    public async Task A_wrongly_filed_upload_is_checked_against_a_second_one()
    {
        var known = new FakeKnown { Misfiled = { ["S08E02"] = 7777 } };
        var checks = await Check(new FakeReader(802), known, E(8, 2));
        Assert.Equal(EpisodeCheckState.Confirmed, checks[0].StateFor(E(8, 2)));
    }

    [Fact]
    public async Task No_subtitles_or_no_downloads_left_is_unknown_not_wrong()
    {
        var checks = await Check(new FakeReader(801, null, 803), new FakeKnown(limit: 1), E(8, 1), E(8, 2), E(8, 3));
        Assert.Equal([EpisodeCheckState.Confirmed, EpisodeCheckState.Unknown, EpisodeCheckState.Unknown],
            checks.Select((c, i) => c.StateFor(E(8, i + 1))));
        Assert.Contains("no English subtitles", checks[1].Note);
        Assert.Equal("used up", checks[2].Note);
    }

    /// <summary>Reads each file as the given parts, each a seed, with a share of the words misread.</summary>
    private sealed class PartsReader(double misread, params int[] seeds) : IDiscSubtitleReader
    {
        public Task<DiscDialogue> ReadAsync(string file, int parts, CancellationToken cancellationToken = default)
        {
            var random = new Random(3);
            return Task.FromResult(new DiscDialogue(Enumerable.Range(0, parts).Select(p => (IReadOnlyList<string>)Dialogue(seeds[Math.Min(p, seeds.Length - 1)])
                .Select(c => string.Join(' ', c.Split(' ').Select(w => random.NextDouble() < misread ? "q" + w + "x" : w))).ToList()).ToList()));
        }
    }

    private static async Task<EpisodeCheck> CheckLong(PartsReader reader, EpisodeSlot slot) =>
        (await new EpisodeChecker(reader, new FakeKnown()).CheckAsync(Show, Guide(), [new EpisodeFile("0", [slot]) { MayHoldTwo = true }], cancellationToken: Ct))[0];

    private static EpisodeSlot Double(int episode) => E(8, episode) with { LastEpisode = episode + 1 };

    [Fact]
    public async Task A_title_with_two_episodes_is_confirmed_as_both_and_not_as_the_first()
    {
        Assert.Equal(EpisodeCheckState.Confirmed, (await CheckLong(new PartsReader(0, 802, 803), Double(2))).StateFor(Double(2)));

        var named = await CheckLong(new PartsReader(0, 802, 803), E(8, 2));
        Assert.Equal(EpisodeCheckState.Mismatch, named.StateFor(E(8, 2)));
        Assert.Equal("S08E02-E03", named.Match!.Code);
        Assert.Equal("Into the Dalek and Robot of Sherwood", EpisodeSlot.Join(E(8, 2, "Into the Dalek"), E(8, 3, "Robot of Sherwood")).Title);
    }

    [Fact]
    public async Task A_long_title_with_one_episode_is_that_episode()
    {
        Assert.Equal(EpisodeCheckState.Confirmed, (await CheckLong(new PartsReader(0, 802), E(8, 2))).StateFor(E(8, 2)));
    }

    [Fact]
    public async Task A_title_of_which_half_is_known_is_not_confirmed()
    {
        var check = await CheckLong(new PartsReader(0, 802, 9001), E(8, 2));
        Assert.Equal(EpisodeCheckState.Unknown, check.StateFor(E(8, 2)));
        Assert.Contains("Only half of this title matches S08E02", check.Note);
    }

    [Theory]
    [InlineData(0.3)]
    [InlineData(0.45)]
    public async Task Badly_read_subtitles_still_find_their_episode(double misread)
    {
        var checks = await new EpisodeChecker(new PartsReader(misread, 802), new FakeKnown()).CheckAsync(Show, Guide(), [new EpisodeFile("0", [E(8, 2)])], cancellationToken: Ct);
        Assert.Equal(EpisodeCheckState.Confirmed, checks[0].StateFor(E(8, 2)));
    }

    [Fact]
    public async Task Subtitles_read_too_badly_are_unknown_not_wrong()
    {
        var checks = await new EpisodeChecker(new PartsReader(0.6, 802), new FakeKnown()).CheckAsync(Show, Guide(), [new EpisodeFile("0", [E(8, 2)])], cancellationToken: Ct);
        Assert.Equal(EpisodeCheckState.Unknown, checks[0].StateFor(E(8, 2)));
        Assert.NotNull(checks[0].Note);
    }

    [Fact]
    public void Another_episode_is_never_a_match_for_being_badly_read()
    {
        Assert.False(DialogueMatcher.IsMatch(0.13, 0.01, 5, 0.85)); // read well: another episode with the same phrases
        Assert.False(DialogueMatcher.IsMatch(0.12, 0.05, 5, 0.5));  // no clear lead
        Assert.False(DialogueMatcher.IsMatch(0.12, 0, 1, 0.5));     // too few to compare with
        Assert.True(DialogueMatcher.IsMatch(0.12, 0.02, 5, 0.5));
    }

    // What is saved unasked.

    private static ReviewNotes Notes(string[] flags, params EpisodeCheck[] checks) => new()
    {
        Kind = LibraryKind.TvShow, SaveAfterCheck = true, Flags = flags, Episodes = [E(8, 1), E(8, 2)], SubtitleChecks = checks,
    };

    [Fact]
    public void Only_contradicted_or_doubtful_discs_wait_after_the_check()
    {
        EpisodeCheck one = new() { Match = E(8, 1) }, two = new() { Match = E(8, 2) }, none = new() { Note = "?" };
        Assert.True(Notes([], one, two).CanSaveUnasked);
        Assert.True(Notes([], none, none).CanSaveUnasked);
        Assert.False(Notes([], one, one).CanSaveUnasked);
        Assert.False(Notes([], one, new() { NotThese = [E(8, 2)] }).CanSaveUnasked);
        Assert.True(Notes(["45 min"], one, two).CanSaveUnasked);
        Assert.False(Notes(["45 min"], one, none).CanSaveUnasked);
        Assert.False((Notes(["another series?"], one, two) with { ShowInDoubt = true }).CanSaveUnasked);
        Assert.False((Notes([], one, two) with { SaveAfterCheck = false }).CanSaveUnasked);
        // The result survives a restart with the held files.
        Assert.True(ReviewNotes.FromJson(Notes([], one, two).ToJson())!.CanSaveUnasked);
    }

    [Fact]
    public void A_clear_disc_is_held_only_while_the_check_is_on()
    {
        var disc = Rewind.Core.Ripping.MakeMkv.MakeMkvInfoParser.Parse(FakeProcessRunner.Fixture("makemkv-info-dvd-tv-span.txt"));
        var guide = new EpisodeGuide(TvMazeClient.ParseEpisodes(string.Join('\n', FakeProcessRunner.Fixture("tvmaze-doctor-who-episodes.json"))));
        var settings = new AutoRipSettings(LibraryKind.TvShow, "/lib/Movies", "/lib/Shows", Show: new BatchShow(Show, 1, 13, guide));
        AutoRipPlan Plan(bool saveClear, bool check) => AutoRipPlanner.Plan("/dev/sr0", disc, settings, EpisodeFileStyle.TitleThenCode, saveClear, check);

        Assert.False(Plan(true, false).Job!.HoldForReview);
        var held = Plan(true, true);
        Assert.True(held.Job!.HoldForReview);
        Assert.True(held.Notes!.SaveAfterCheck);
        Assert.False(Plan(false, true).Notes!.SaveAfterCheck);
        Assert.Equal((2, 4), (held.NextSeason, held.NextEpisode));
    }

    // Reading the disc's own subtitles.

    [Fact]
    public async Task Text_subtitles_are_read_and_divided_between_the_episodes_of_one_title()
    {
        const string json = """
            {"container":{"properties":{"duration":200000000000}},"tracks":[{"id":0,"type":"video","properties":{"codec_id":"V_MPEG2"}},
             {"id":3,"type":"subtitles","properties":{"codec_id":"S_VOBSUB","language":"fre"}},
             {"id":4,"type":"subtitles","properties":{"codec_id":"S_VOBSUB","language":"eng"}},
             {"id":5,"type":"subtitles","properties":{"codec_id":"S_TEXT/UTF8","language":"eng","forced_track":false}},
             {"id":6,"type":"subtitles","properties":{"codec_id":"S_TEXT/UTF8","language":"eng","forced_track":true}}]}
            """;
        var runner = new FakeProcessRunner(spec =>
        {
            if (spec.FileName.EndsWith("mkvmerge", StringComparison.Ordinal)) return (0, [json]);
            foreach (var a in spec.Arguments.Where(a => a.EndsWith(".srt", StringComparison.Ordinal))) File.WriteAllText(a[(a.IndexOf(':') + 1)..], Srt(Dialogue(1)));
            return (0, []);
        });
        var result = await new DiscSubtitleReader(runner).ReadAsync("/rip/title.mkv", 2, Ct);

        Assert.Null(result.Problem);
        Assert.Equal(["5", "4"], runner.Calls[1].Arguments.Skip(2).Select(a => a.Split(':')[0]));
        Assert.Equal([Dialogue(1)[8..93], Dialogue(1)[108..193]], result.Parts);
        Assert.False(Directory.Exists(Path.GetDirectoryName(runner.Calls[1].Arguments[2].Split(':')[1])));
    }

    [Fact]
    public async Task Tesseract_reads_the_decoded_pictures()
    {
        var runner = new ProcessRunner();
        Assert.SkipWhen(runner.Resolve("tesseract") is null, "tesseract is not installed.");
        var dvd = new VobSubFile(File.ReadAllText(Fixture("subtitles.idx")), File.ReadAllBytes(Fixture("subtitles.sub")));
        var file = Path.Combine(_dir, "0.pgm");
        await File.WriteAllBytesAsync(file, dvd.Decode(dvd.Entries[0].Offset)!.ToPgm(2), Ct);
        var result = await runner.RunAsync(new ProcessSpec("tesseract", file, "-", "-l", "eng", "--psm", "6"), cancellationToken: Ct);
        Assert.Equal(DialogueMatcher.Words("Where did the lighthouse keeper go? He said he would be home"), DialogueMatcher.Words(string.Join('\n', result.StdOut)));
    }

    // OpenSubtitles.

    private sealed class FakeApi(Func<HttpRequestMessage, string, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        public List<(string Url, string Body, string? Key, string? Auth)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Add((request.RequestUri!.ToString(), body, request.Headers.TryGetValues("Api-Key", out var k) ? k.Single() : null, request.Headers.Authorization?.ToString()));
            var (code, text) = answer(request, body);
            return new HttpResponseMessage(code) { Content = new StringContent(text) };
        }
    }

    private static string Upload(int file, int downloads, int? season, int? episode, string title, int parent = 436992, int files = 1) => JsonSerializer.Serialize(new
    {
        attributes = new
        {
            download_count = downloads,
            files = Enumerable.Range(0, files).Select(_ => new { file_id = file }),
            feature_details = new { title, season_number = season, episode_number = episode, parent_imdb_id = parent, parent_title = "Doctor Who" },
        },
    });

    private OpenSubtitlesClient Client(FakeApi api, OpenSubtitlesAccount? account = null) =>
        new(new HttpClient(api), () => account ?? new("key"), "1.0", _dir, new Uri("http://localhost/api/v1/"));

    [Fact]
    public async Task The_most_downloaded_upload_of_the_right_episode_is_fetched_once()
    {
        var api = new FakeApi((r, body) => r.RequestUri!.AbsolutePath switch
        {
            "/api/v1/subtitles" => (HttpStatusCode.OK, $$"""{"data":[{{Upload(1, 10, 8, 1, "Deep Breath")}},{{Upload(2, 99, 8, 1, "Deep Breath")}},{{Upload(3, 500, 8, 1, "Some Prequel")}},{{Upload(4, 600, 8, 1, "Deep Breath", files: 2)}},{{Upload(5, 700, 8, 1, "Deep Breath", parent: 1)}}]}"""),
            "/api/v1/login" => (HttpStatusCode.OK, """{"token":"tok","base_url":"api.example.org","user":{"allowed_downloads":20}}"""),
            "/api/v1/download" => (HttpStatusCode.OK, """{"link":"https://dl.example/file.srt","remaining":19}"""),
            _ => (HttpStatusCode.OK, "subtitle text"),
        });
        var client = Client(api, new("key", "me", "secret"));
        Assert.Equal("subtitle text", await client.GetAsync(Show, E(8, 1, "Deep Breath"), cancellationToken: Ct));
        Assert.Equal("subtitle text", await client.GetAsync(Show, E(8, 1, "Deep Breath"), cancellationToken: Ct));

        Assert.Equal(4, api.Calls.Count);
        Assert.EndsWith("subtitles?ai_translated=exclude&episode_number=1&foreign_parts_only=exclude&languages=en&machine_translated=exclude&parent_imdb_id=436992&season_number=8", api.Calls[0].Url);
        Assert.Contains("\"file_id\":2", api.Calls[2].Body);
        // A login answer naming a foreign server must not get the token sent there, and the link gets no key.
        Assert.StartsWith("http://localhost/", api.Calls[2].Url);
        Assert.Equal("Bearer tok", api.Calls[2].Auth);
        Assert.Equal((null, null), (api.Calls[3].Key, api.Calls[3].Auth));
    }

    [Theory]
    [InlineData("me@example.org", "not your email address")]
    [InlineData("me", "Check the user name and password")]
    public async Task A_refused_login_is_explained_and_the_key_still_works(string user, string advice)
    {
        var api = new FakeApi((r, body) => r.RequestUri!.AbsolutePath switch
        {
            "/api/v1/login" => (HttpStatusCode.BadRequest, """{"message":"Error, invalid username/password","status":400}"""),
            "/api/v1/subtitles" => (HttpStatusCode.OK, $$"""{"data":[{{Upload(1, 10, 8, 1, "Deep Breath")}},{{Upload(2, 9, 8, 1, "Deep Breath")}}]}"""),
            "/api/v1/download" => (HttpStatusCode.OK, """{"link":"https://dl.example/file.srt"}"""),
            _ => (HttpStatusCode.OK, "{}"),
        });
        var client = Client(api, new("key", user, "secret"));

        var shown = await client.TestAsync(Ct);
        Assert.StartsWith("The API key works", shown);
        Assert.Contains(advice, shown);
        Assert.Contains("It said: \"Error, invalid username/password\"", shown);
        Assert.DoesNotContain("secret", shown);

        // Checks go on with the key alone, without trying the login again for every file.
        Assert.Equal("{}", await client.GetAsync(Show, E(8, 1, "Deep Breath"), cancellationToken: Ct));
        Assert.Equal("{}", await client.GetAsync(Show, E(8, 1, "Deep Breath"), version: 1, cancellationToken: Ct));
        Assert.Single(api.Calls, c => c.Url.EndsWith("/login", StringComparison.Ordinal));
        Assert.All(api.Calls, c => Assert.Null(c.Auth));
    }

    [Fact]
    public async Task Specials_are_found_by_title()
    {
        var api = new FakeApi((r, _) => r.RequestUri!.AbsolutePath.EndsWith("/subtitles", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, $$"""{"data":[{{Upload(1, 900, 8, 2, "Into the Dalek")}},{{Upload(2, 5, null, null, "Doctor Who: The Day of the Doctor")}}]}""")
            : r.RequestUri.AbsolutePath.EndsWith("/download", StringComparison.Ordinal) ? (HttpStatusCode.OK, """{"link":"https://dl.example/2"}""") : (HttpStatusCode.OK, "text"));
        Assert.Equal("text", await Client(api).GetAsync(Show, Special, cancellationToken: Ct));
        Assert.Contains("query=doctor+who+the+day+of+the+doctor", api.Calls[0].Url);
        Assert.Contains("\"file_id\":2", api.Calls[1].Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotAcceptable, "used up")]
    [InlineData(HttpStatusCode.Forbidden, "API key")]
    [InlineData(HttpStatusCode.BadGateway, "502")]
    public async Task Refusals_say_what_to_do(HttpStatusCode code, string says)
    {
        var ex = await Assert.ThrowsAsync<SubtitleSourceException>(() => Client(new FakeApi((_, _) => (code, ""))).GetAsync(Show, E(8, 1), cancellationToken: Ct));
        Assert.Contains(says, ex.Message);
    }

    [Fact]
    public void The_account_file_is_private_and_goes_when_emptied()
    {
        var path = Path.Combine(_dir, "sub", "opensubtitles.json");
        var account = new OpenSubtitlesAccount("key", "me", "secret");
        account.Save(path);
        Assert.Equal(account, OpenSubtitlesAccount.Load(path));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.DoesNotContain("secret", account.ToString());
        new OpenSubtitlesAccount().Save(path);
        Assert.False(File.Exists(path));
    }
}
