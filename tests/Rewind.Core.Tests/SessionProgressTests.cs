using Rewind.Core.Discs;
using Rewind.Core.Ripping;

namespace Rewind.Core.Tests;

public class SessionProgressTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rewind-progress-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static TitleInfo T(int id) => new(id, null, TimeSpan.FromMinutes(44), 100, 0, null, null, []);

    [Fact]
    public void A_box_set_disc_is_listed_under_its_show_with_its_episodes_and_kept_across_restarts()
    {
        var root = Path.Combine(_dir, "Shows");
        var show = Path.Combine(root, "Doctor Who (2005)", "Season 01");
        var job = new RipJob("/dev/sr0", "DOCTOR_WHO_S1_D1", root,
        [
            new PlannedTitle(T(1), Path.Combine(show, "RoseS01E01.mkv")),
            new PlannedTitle(T(2), Path.Combine(show, "The End of the WorldS01E02.mkv")),
            new PlannedTitle(T(3), Path.Combine(show, "The Unquiet DeadS01E03.mkv")),
        ]);
        var path = Path.Combine(_dir, "progress.json");
        var progress = new SessionProgress(path);

        progress.Update(job);
        var listed = Assert.Single(new SessionProgress(path).All);
        Assert.Equal("Doctor Who (2005)", listed.Group);
        Assert.Equal("S01E01–S01E03", listed.Covers);
        Assert.Equal(DiscProgressState.Reading, listed.State);

        progress.Clear();
        Assert.Single(progress.All); // still reading: not cleared
    }

    [Fact]
    public void A_movie_goes_under_movies()
    {
        var root = Path.Combine(_dir, "Movies");
        var job = new RipJob("/dev/sr0", "INCEPTION", root, [new PlannedTitle(T(0), Path.Combine(root, "Inception (2010)", "Inception (2010).mkv"))]);
        Assert.Equal("Movies", SessionProgress.GroupOf(job));
        Assert.Equal("Inception (2010)", SessionProgress.CoversOf(job));
    }
}
