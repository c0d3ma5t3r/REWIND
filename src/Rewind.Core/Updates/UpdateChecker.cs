using System.Text.Json;
using Rewind.Core.Settings;

namespace Rewind.Core.Updates;

/// <summary>A dependency REWIND wraps or ships, and where its releases are published.</summary>
public sealed record Dependency(string Name, string Pinned, string Role, string ProjectUrl, Uri Source, Func<string, IReadOnlyList<Release>> Parse);

/// <summary>What the check found for one dependency.</summary>
public sealed record DependencyStatus(
    string Name,
    string Pinned,
    string Role,
    string ProjectUrl,
    string? Latest,
    IReadOnlyList<Release> Newer,
    string? Error)
{
    public bool HasUpdate => Newer.Count > 0;
}

/// <summary>The last check, kept in ~/.cache/rewind/updates.json so the screen opens with it.</summary>
public sealed record UpdateReport(DateTime CheckedUtc, IReadOnlyList<DependencyStatus> Dependencies)
{
    public int UpdateCount => Dependencies.Count(d => d.HasUpdate);
}

/// <summary>
/// Compares the versions REWIND is built with against the latest releases, and collects the release
/// notes of every newer version. REWIND can't replace the libraries inside its AppImage, so a newer
/// version means a newer REWIND release is due; the screen says so and shows what changed.
/// </summary>
public sealed class UpdateChecker(HttpClient http)
{
    public static IReadOnlyList<Dependency> Dependencies { get; } =
    [
        new("MakeMKV", PinnedVersions.MakeMkv, "Scans and rips discs (makemkvcon, inside the AppImage)",
            "https://www.makemkv.com/", ReleaseSources.MakeMkvDownloads, ReleaseSources.ParseMakeMkvDownloads),
        new("mpv", PinnedVersions.Mpv, "Plays discs and files (inside the AppImage)",
            "https://mpv.io/", ReleaseSources.GitHubReleases("mpv-player/mpv"), ReleaseSources.ParseGitHubReleases),
        new("libbluray", PinnedVersions.LibBluray, "Reads Blu-ray discs for mpv (inside the AppImage)",
            "https://www.videolan.org/developers/libbluray.html", ReleaseSources.LibBlurayChangeLog, ReleaseSources.ParseLibBlurayChangeLog),
        new("HandBrake", PinnedVersions.HandBrake, "Transcodes rips (HandBrakeCLI, for the Transcode milestone)",
            "https://handbrake.fr/", ReleaseSources.GitHubReleases("HandBrake/HandBrake"), ReleaseSources.ParseGitHubReleases),
        new("Avalonia", PinnedVersions.Avalonia, "REWIND's user interface toolkit",
            "https://avaloniaui.net/", ReleaseSources.GitHubReleases("AvaloniaUI/Avalonia"), ReleaseSources.ParseGitHubReleases),
    ];

    public static string CachePath => Path.Combine(XdgPaths.CacheHome, "rewind", "updates.json");

    public async Task<UpdateReport> CheckAsync(IReadOnlyList<Dependency>? dependencies = null, CancellationToken cancellationToken = default)
    {
        var deps = dependencies ?? Dependencies;
        var results = await Task.WhenAll(deps.Select(d => CheckOneAsync(d, cancellationToken))).ConfigureAwait(false);
        return new UpdateReport(DateTime.UtcNow, results);
    }

    private async Task<DependencyStatus> CheckOneAsync(Dependency d, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, d.Source);
            if (d.Source.Host == "api.github.com") request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if ((int)response.StatusCode is 403 or 429 && d.Source.Host == "api.github.com"
                && response.Headers.TryGetValues("X-RateLimit-Remaining", out var left) && left.FirstOrDefault() == "0")
                return Failed(d, "GitHub's hourly limit for checks without an account was reached. Try again later.");
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return Compare(d, d.Parse(body));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            return Failed(d, ex switch
            {
                TaskCanceledException => $"{d.Source.Host} did not answer in time.",
                HttpRequestException { StatusCode: { } code } => $"{d.Source.Host} answered HTTP {(int)code}.",
                HttpRequestException => $"Couldn't reach {d.Source.Host}: {ex.Message}",
                _ => $"Couldn't read the answer from {d.Source.Host}: {ex.Message}",
            });
        }
    }

    /// <summary>The newest release, and every release newer than the pinned version, newest first.</summary>
    public static DependencyStatus Compare(Dependency d, IReadOnlyList<Release> releases)
    {
        if (releases.Count == 0) return Failed(d, "No releases were found.");
        var newer = releases.Where(r => ReleaseSources.Compare(r.Version, d.Pinned) > 0).ToList();
        return new DependencyStatus(d.Name, d.Pinned, d.Role, d.ProjectUrl, releases[0].Version, newer, null);
    }

    private static DependencyStatus Failed(Dependency d, string error) =>
        new(d.Name, d.Pinned, d.Role, d.ProjectUrl, null, [], error);

    public static UpdateReport? LoadCached(string? path = null)
    {
        try
        {
            var file = path ?? CachePath;
            if (!File.Exists(file)) return null;
            var report = JsonSerializer.Deserialize<UpdateReport>(File.ReadAllText(file));
            // A cache from an older REWIND compares against that build's pins: drop it.
            if (report is null || report.Dependencies.Any(c => Dependencies.FirstOrDefault(d => d.Name == c.Name)?.Pinned != c.Pinned))
                return null;
            return report;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    public static void Save(UpdateReport report, string? path = null)
    {
        var file = path ?? CachePath;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(report));
    }
}
