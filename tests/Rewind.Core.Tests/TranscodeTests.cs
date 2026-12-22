using Rewind.Core.Discs;
using Rewind.Core.Naming;
using Rewind.Core.Ripping;
using Rewind.Core.Transcode;

namespace Rewind.Core.Tests;

public class TranscodeTests
{
    private static TitleInfo T(int id) => new(id, null, TimeSpan.FromMinutes(90), 100, 0, null, null, []);

    [Fact]
    public void Blu_ray_encodes_are_10_bit_hevc_keeping_every_track_and_chapter()
    {
        var args = HandBrakeEncoder.Arguments("in.mkv", "out.mkv", DiscType.BluRay, new EncodeSettings());
        var line = string.Join(' ', args);

        Assert.Contains("--encoder x265_10bit", line);
        Assert.Contains("--encoder-preset slow", line);
        Assert.Contains("--quality 21", line);
        Assert.Contains("--all-audio", line);
        Assert.Contains("--all-subtitles", line);
        Assert.Contains("--markers", line);
        Assert.Contains("--audio-fallback opus", line);
        Assert.DoesNotContain("--decomb", line);
    }

    [Fact]
    public void Dvd_encodes_use_their_own_quality_and_fix_telecine_and_combing()
    {
        var args = HandBrakeEncoder.Arguments("in.mkv", "out.mkv", DiscType.Dvd, new EncodeSettings(BlurayQuality: 22, DvdQuality: 19, Preset: "slower"));
        var line = string.Join(' ', args);

        Assert.Contains("--quality 19", line);
        Assert.Contains("--encoder-preset slower", line);
        Assert.Contains("--detelecine", line);
        Assert.Contains("--decomb", line);
    }

    [Theory]
    [InlineData("Encoding: task 1 of 1, 45.67 % (30.12 fps, avg 29.80 fps, ETA 00h41m10s)", 0.4567)]
    [InlineData("Encoding: task 1 of 1, 100.00 %", 1.0)]
    [InlineData("Muxing: this may take awhile...", null)]
    public void Progress_is_read_from_handbrake_status_lines(string line, double? expected)
    {
        var p = HandBrakeEncoder.ParseProgress(line);
        if (expected is null) Assert.Null(p);
        else Assert.Equal(expected.Value, p!.Value, 4);
    }

    [Fact]
    public void Ripping_both_puts_the_lossless_copy_under_the_same_name_in_its_own_library()
    {
        var root = Path.Combine("/lib", "Shows");
        var plan = RipPlanner.Plan(new RipRequest
        {
            Kind = LibraryKind.TvShow,
            Titles = [T(0), T(1)],
            Root = root,
            Series = new SeriesName("Doctor Who", 2005),
            Season = 1,
            FirstEpisode = 1,
            Output = RipOutput.Both,
        });

        var files = plan.SelectMany(p => p.AllTargets).ToList();
        Assert.Equal(4, files.Count);
        var smaller = files.Where(f => f.StartsWith(root + "/", StringComparison.Ordinal)).ToList();
        var lossless = files.Where(f => f.StartsWith("/lib/Shows (lossless)/", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, smaller.Count);
        Assert.Equal(smaller.Select(f => Path.GetRelativePath(root, f)), lossless.Select(f => Path.GetRelativePath("/lib/Shows (lossless)", f)));
    }

    [Theory]
    [InlineData(RipOutput.Lossless, false)]
    [InlineData(RipOutput.Smaller, true)]
    public void A_single_choice_saves_one_file_at_the_planned_name(RipOutput output, bool encoded)
    {
        var plan = RipPlanner.Plan(new RipRequest
        {
            Kind = LibraryKind.Movie, Titles = [T(0)], Root = "/lib/Movies", MainTitleId = 0,
            Movie = new MovieName("Inception", 2010), Output = output,
        });

        var file = Assert.Single(plan[0].Output.Files(plan[0].TargetPath));
        Assert.Equal("/lib/Movies/Inception (2010)/Inception (2010).mkv", file.Path);
        Assert.Equal(encoded, file.Encoded);
    }

    [Fact]
    public void A_chosen_lossless_folder_is_used_instead_of_the_default()
    {
        var plan = RipPlanner.Plan(new RipRequest
        {
            Kind = LibraryKind.Movie, Titles = [T(0)], Root = "/lib/Movies", MainTitleId = 0,
            Movie = new MovieName("Inception", 2010), Output = RipOutput.Both, LosslessRoot = "/nas/Remux",
        });

        Assert.Contains("/nas/Remux/Inception (2010)/Inception (2010).mkv", plan[0].AllTargets);
    }

    [Fact]
    public void The_default_lossless_folder_sits_beside_the_library_folder()
    {
        Assert.Equal("/lib/Movies (lossless)", OutputPlan.DefaultLosslessRoot("/lib/Movies/"));
    }
}
