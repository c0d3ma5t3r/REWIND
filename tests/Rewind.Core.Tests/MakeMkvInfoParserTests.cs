using Rewind.Core.Discs;
using Rewind.Core.Ripping.MakeMkv;

namespace Rewind.Core.Tests;

public class MakeMkvInfoParserTests
{
    private static readonly DiscInfo Disc = MakeMkvInfoParser.Parse(FakeProcessRunner.Fixture("makemkv-info-bluray.txt"));

    [Fact]
    public void Reads_disc_type_name_and_label()
    {
        Assert.Equal(DiscType.BluRay, Disc.Type);
        Assert.Equal("Sample Feature", Disc.Name);
        Assert.Equal("SAMPLE_FEATURE", Disc.VolumeLabel);
        Assert.Equal(3, Disc.Titles.Count);
    }

    [Fact]
    public void Reads_title_length_size_and_chapters()
    {
        var t = Disc.Titles[0];
        Assert.Equal(new TimeSpan(2, 28, 14), t.Duration);
        Assert.Equal(41231686041L, t.SizeBytes);
        Assert.Equal(32, t.Chapters);
        Assert.Equal("00800.mpls", t.SourceFileName);
        Assert.Equal("Sample_Feature_t00.mkv", t.OutputFileName);
    }

    [Fact]
    public void Longest_title_is_the_main_feature() => Assert.Equal(0, Disc.MainFeature!.Id);

    [Fact]
    public void Reads_tracks_with_languages_and_flags()
    {
        var tracks = Disc.Titles[0].Tracks;
        Assert.Equal(6, tracks.Count);
        Assert.Equal(TrackType.Video, tracks[0].Type);
        Assert.Equal("1920x1080", tracks[0].VideoSize);

        var commentary = tracks[2];
        Assert.Equal(TrackType.Audio, commentary.Type);
        Assert.True(commentary.IsCommentary);
        Assert.Equal("English AC3 5.1 (commentary)", commentary.Label);

        var forced = tracks[5];
        Assert.Equal(TrackType.Subtitle, forced.Type);
        Assert.Equal("spa", forced.LanguageCode);
        Assert.True(forced.Flags.HasFlag(TrackFlags.ForcedSubtitles));
    }

    [Theory]
    [InlineData("2:28:14", 2, 28, 14)]
    [InlineData("0:04:33", 0, 4, 33)]
    [InlineData("12:00:01", 12, 0, 1)]
    public void Parses_durations(string s, int h, int m, int sec) =>
        Assert.Equal(new TimeSpan(h, m, sec), MakeMkvInfoParser.ParseDuration(s));

    [Fact]
    public void Collects_messages() =>
        Assert.Contains(MakeMkvInfoParserMessages(), m => m.Code == 5011);

    private static IReadOnlyList<MakeMkvMessage> MakeMkvInfoParserMessages()
    {
        var p = new MakeMkvInfoParser();
        foreach (var line in FakeProcessRunner.Fixture("makemkv-info-bluray.txt")) p.Feed(line);
        return p.Messages;
    }
}
