using System.Globalization;
using System.Text;

namespace Rewind.Core.Naming;

public sealed record MovieName(string Title, int? Year = null, string? ImdbId = null, string? Edition = null);

public sealed record SeriesName(string Title, int? Year = null, string? ImdbId = null);

/// <summary>How episode files are named. Both are read by Jellyfin (its first episode pattern).</summary>
public enum EpisodeFileStyle
{
    /// <summary><c>RoseS01E01.mkv</c>: the episode title with spaces and punctuation removed, then the code.</summary>
    TitleThenCode,

    /// <summary><c>Doctor Who S01E01 Rose.mkv</c>: the style in Jellyfin's documentation.</summary>
    SeriesCodeTitle,
}

/// <summary>Jellyfin's extras folder names for movies and shows.</summary>
public enum ExtraKind
{
    Extras,
    Featurettes,
    BehindTheScenes,
    DeletedScenes,
    Interviews,
    Scenes,
    Shorts,
    Trailers,
}

/// <summary>
/// Builds library paths in Jellyfin's naming conventions
/// (https://jellyfin.org/docs/general/server/media/movies and .../shows). The same layout works for Plex.
/// </summary>
public static partial class JellyfinNamer
{
    public const string Extension = ".mkv";

    /// <summary><c>Movies/Movie (2010)/Movie (2010).mkv</c>, or with " - Edition" on the file.</summary>
    public static string MoviePath(string moviesRoot, MovieName movie)
    {
        var folder = MovieFolderName(movie);
        var file = folder;
        if (!string.IsNullOrWhiteSpace(movie.Edition)) file += " - " + Clean(movie.Edition);
        return Path.Combine(moviesRoot, folder, file + Extension);
    }

    /// <summary><c>Movies/Movie (2010)/featurettes/Name.mkv</c>.</summary>
    public static string MovieExtraPath(string moviesRoot, MovieName movie, ExtraKind kind, string name) =>
        Path.Combine(moviesRoot, MovieFolderName(movie), ExtraFolder(kind), Clean(name) + Extension);

    /// <summary>
    /// <c>Shows/Series (2018)/Season 01/Series S01E01.mkv</c>; with <paramref name="lastEpisode"/>,
    /// a two-part title becomes <c>S01E01-E02</c>. With an episode title, the file is
    /// <c>RoseS01E01.mkv</c> (<see cref="EpisodeFileStyle.TitleThenCode"/>) or
    /// <c>Series S01E01 Rose.mkv</c> (<see cref="EpisodeFileStyle.SeriesCodeTitle"/>).
    /// </summary>
    public static string EpisodePath(string showsRoot, SeriesName series, int season, int episode, int? lastEpisode = null,
        string? episodeTitle = null, EpisodeFileStyle style = EpisodeFileStyle.TitleThenCode)
    {
        if (season < 0) throw new ArgumentOutOfRangeException(nameof(season));
        if (episode < 1) throw new ArgumentOutOfRangeException(nameof(episode));
        var code = string.Create(CultureInfo.InvariantCulture, $"S{season:00}E{episode:00}");
        if (lastEpisode is { } last && last > episode)
            code += string.Create(CultureInfo.InvariantCulture, $"-E{last:00}");
        var compact = Compact(episodeTitle);
        var file = (style, compact.Length > 0) switch
        {
            (EpisodeFileStyle.TitleThenCode, true) => compact + code,
            (EpisodeFileStyle.SeriesCodeTitle, true) => $"{Clean(series.Title)} {code} {Clean(episodeTitle)}",
            _ => $"{Clean(series.Title)} {code}",
        };
        return Path.Combine(showsRoot, SeriesFolderName(series), SeasonFolder(season), file + Extension);
    }

    /// <summary>
    /// "The Doctor's Wife" → "TheDoctorsWife": letters and digits only, for names glued to the episode
    /// code. Jellyfin takes the first SxxEyy in a file name, so a title that contains one is dropped.
    /// </summary>
    public static string Compact(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return string.Empty;
        var sb = new StringBuilder(title.Length);
        foreach (var c in title.Normalize(NormalizationForm.FormC))
            if (char.IsLetterOrDigit(c)) sb.Append(c);
        // A title that itself looks like an episode code ("S2E3") would confuse the parser: drop it.
        var text = sb.ToString();
        return EpisodeCodeLike().IsMatch(text) ? string.Empty : text;
    }

    /// <summary><c>Shows/Series (2018)/Season 00/Name.mkv</c> for specials.</summary>
    public static string SpecialPath(string showsRoot, SeriesName series, string name) =>
        Path.Combine(showsRoot, SeriesFolderName(series), SeasonFolder(0), Clean(name) + Extension);

    /// <summary><c>Shows/Series (2018)/extras/Name.mkv</c>.</summary>
    public static string SeriesExtraPath(string showsRoot, SeriesName series, ExtraKind kind, string name) =>
        Path.Combine(showsRoot, SeriesFolderName(series), ExtraFolder(kind), Clean(name) + Extension);

    public static string MovieFolderName(MovieName movie)
    {
        var name = WithYear(movie.Title, movie.Year);
        if (!string.IsNullOrWhiteSpace(movie.ImdbId)) name += $" [imdbid-{Clean(movie.ImdbId).ToLowerInvariant()}]";
        return name;
    }

    public static string SeriesFolderName(SeriesName series)
    {
        var name = WithYear(series.Title, series.Year);
        if (!string.IsNullOrWhiteSpace(series.ImdbId)) name += $" [imdbid-{Clean(series.ImdbId).ToLowerInvariant()}]";
        return name;
    }

    /// <summary>Always zero-padded: "Season 01", never "S01".</summary>
    public static string SeasonFolder(int season) =>
        string.Create(CultureInfo.InvariantCulture, $"Season {season:00}");

    public static string ExtraFolder(ExtraKind kind) => kind switch
    {
        ExtraKind.Featurettes => "featurettes",
        ExtraKind.BehindTheScenes => "behind the scenes",
        ExtraKind.DeletedScenes => "deleted scenes",
        ExtraKind.Interviews => "interviews",
        ExtraKind.Scenes => "scenes",
        ExtraKind.Shorts => "shorts",
        ExtraKind.Trailers => "trailers",
        _ => "extras",
    };

    /// <summary>
    /// Makes a name safe as one path segment on Linux and on SMB/NFS shares a NAS serves to Windows
    /// clients: drops / \ : * ? " &lt; &gt; | and control characters, folds runs of spaces, and trims
    /// trailing dots and spaces.
    /// </summary>
    public static string Clean(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Untitled";
        var sb = new StringBuilder(name.Length);
        foreach (var c in name.Normalize(NormalizationForm.FormC))
        {
            if (char.IsControl(c)) continue;
            switch (c)
            {
                case ':':
                    sb.Append(" -");
                    break;
                case '/' or '\\' or '|':
                    sb.Append(" - ");
                    break;
                case '*' or '?' or '"' or '<' or '>':
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }
        var collapsed = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        collapsed = collapsed.Replace(" - -", " -", StringComparison.Ordinal).TrimEnd('.', ' ').TrimStart();
        return collapsed.Length == 0 ? "Untitled" : collapsed;
    }

    /// <summary>
    /// Turns a disc volume label such as <c>THE_BIG_MOVIE_2010</c> into a starting title, "The Big Movie".
    /// </summary>
    public static string TitleFromLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return string.Empty;
        var words = label.Replace('_', ' ').Replace('.', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !(w.Length == 4 && int.TryParse(w, out var y) && y is > 1900 and < 2100))
            .Where(w => !string.Equals(w, "BD", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(w, "DVD", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(w, "BLURAY", StringComparison.OrdinalIgnoreCase));
        var ti = CultureInfo.InvariantCulture.TextInfo;
        return string.Join(' ', words.Select(w => ti.ToTitleCase(w.ToLowerInvariant())));
    }

    private static string WithYear(string title, int? year) =>
        year is { } y ? string.Create(CultureInfo.InvariantCulture, $"{Clean(title)} ({y})") : Clean(title);

    [System.Text.RegularExpressions.GeneratedRegex(@"[Ss]\d+[Ee]\d+")]
    private static partial System.Text.RegularExpressions.Regex EpisodeCodeLike();
}
