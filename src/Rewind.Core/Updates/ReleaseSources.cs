using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rewind.Core.Updates;

/// <summary>One published release of a dependency, with its notes when the source has them.</summary>
public sealed record Release(string Version, DateTime? Date, string? Notes, string Url);

/// <summary>
/// Where each dependency publishes its releases, and the parsers for them. All are public pages and
/// APIs that need no account or token: GitHub's releases API (60 requests an hour without a token),
/// VideoLAN's GitLab for libbluray's ChangeLog, and makemkv.com for MakeMKV.
/// </summary>
public static partial class ReleaseSources
{
    public static Uri GitHubReleases(string repo) => new($"https://api.github.com/repos/{repo}/releases?per_page=20");

    public static readonly Uri LibBlurayChangeLog = new("https://code.videolan.org/videolan/libbluray/-/raw/master/ChangeLog");
    public static readonly Uri MakeMkvDownloads = new("https://www.makemkv.com/download/");
    public const string MakeMkvHistory = "https://www.makemkv.com/history/";

    /// <summary>GitHub's releases JSON: published, non-draft, non-prerelease releases, newest first.</summary>
    public static IReadOnlyList<Release> ParseGitHubReleases(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
        var releases = new List<Release>();
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            if (Bool(r, "draft") || Bool(r, "prerelease")) continue;
            var tag = Str(r, "tag_name");
            if (tag is null || VersionOf(tag) is not { } version) continue;
            DateTime? date = DateTime.TryParse(Str(r, "published_at"), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;
            releases.Add(new Release(version, date, Str(r, "body"), Str(r, "html_url") ?? string.Empty));
        }
        return Newest(releases);
    }

    /// <summary>
    /// libbluray's ChangeLog: blocks headed "2026-12-01: Version 1.5.2" followed by "- change" lines.
    /// </summary>
    public static IReadOnlyList<Release> ParseLibBlurayChangeLog(string text)
    {
        var releases = new List<Release>();
        var matches = ChangeLogHeading().Matches(text);
        for (var i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            var end = i + 1 < matches.Count ? matches[i + 1].Index : text.Length;
            var notes = text[(m.Index + m.Length)..end].Trim();
            DateTime? date = DateTime.TryParseExact(m.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d : null;
            releases.Add(new Release(m.Groups["v"].Value, date, notes,
                $"https://code.videolan.org/videolan/libbluray/-/tags/{m.Groups["v"].Value}"));
        }
        return Newest(releases);
    }

    /// <summary>The newest MakeMKV for Linux on the download page, from its makemkv-oss-X.Y.Z.tar.gz link.</summary>
    public static IReadOnlyList<Release> ParseMakeMkvDownloads(string html) =>
        Newest(MakeMkvArchive().Matches(html).Select(m => m.Groups[1].Value).Distinct()
            .Select(v => new Release(v, null, null, MakeMkvHistory)).ToList());

    /// <summary>"v0.42.0", "1.11.2" or "libbluray-1.5.1" → "0.42.0"; null when there is no version.</summary>
    public static string? VersionOf(string tag) => VersionInText().Match(tag) is { Success: true } m ? m.Value : null;

    /// <summary>Compares dotted numeric versions; missing parts count as 0.</summary>
    public static int Compare(string a, string b)
    {
        var x = a.Split('.');
        var y = b.Split('.');
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var p = i < x.Length && int.TryParse(x[i], out var xp) ? xp : 0;
            var q = i < y.Length && int.TryParse(y[i], out var yq) ? yq : 0;
            if (p != q) return p.CompareTo(q);
        }
        return 0;
    }

    private static List<Release> Newest(List<Release> releases)
    {
        releases.Sort((a, b) => Compare(b.Version, a.Version));
        return releases;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    [GeneratedRegex(@"^(?<date>\d{4}-\d{2}-\d{2}):\s*Version\s+(?<v>\d+(?:\.\d+)+)\s*$", RegexOptions.Multiline)]
    private static partial Regex ChangeLogHeading();

    [GeneratedRegex(@"makemkv-oss-(\d+\.\d+\.\d+)\.tar\.gz")]
    private static partial Regex MakeMkvArchive();

    [GeneratedRegex(@"\d+(?:\.\d+)+")]
    private static partial Regex VersionInText();
}
