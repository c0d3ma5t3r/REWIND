using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rewind.Core.Metadata;

public sealed record TvShow(int Id, string Name, int? Year, string? ImdbId, string Url);

/// <summary>An episode as TVmaze lists it. Specials have no number and keep the season they aired in.</summary>
public sealed record TvEpisode(int Season, int? Number, string Name, int? Runtime = null, bool IsSpecial = false);

/// <summary>
/// Episode titles from TVmaze (https://www.tvmaze.com/api): free, no account or key, and its data is
/// CC BY-SA, so the Rip screen credits TVmaze with a link. Looks a show up by IMDb id when there is one,
/// otherwise by name, and lists its episodes including specials (season 0 in Jellyfin).
/// </summary>
public sealed partial class TvMazeClient(HttpClient http, Uri? baseUri = null)
{
    public const string Credit = "Episode titles from TVmaze";
    public const string CreditUrl = "https://www.tvmaze.com/";

    private readonly Uri _base = baseUri ?? new Uri("https://api.tvmaze.com/");

    /// <summary>The show, or null when TVmaze has nothing for it.</summary>
    public async Task<TvShow?> FindShowAsync(string name, string? imdbId, CancellationToken cancellationToken = default)
    {
        if (imdbId is { } id && ImdbIdPattern().IsMatch(id.Trim()))
        {
            // TVmaze answers a lookup with a redirect to the show, which HttpClient follows.
            var byImdb = await GetAsync($"lookup/shows?imdb={Uri.EscapeDataString(id.Trim())}", cancellationToken).ConfigureAwait(false);
            if (byImdb is not null) return ParseShow(byImdb);
        }
        if (string.IsNullOrWhiteSpace(name)) return null;
        var byName = await GetAsync($"singlesearch/shows?q={Uri.EscapeDataString(name.Trim())}", cancellationToken).ConfigureAwait(false);
        return byName is null ? null : ParseShow(byName);
    }

    public async Task<IReadOnlyList<TvEpisode>> EpisodesAsync(int showId, CancellationToken cancellationToken = default)
    {
        var json = await GetAsync($"shows/{showId}/episodes?specials=1", cancellationToken).ConfigureAwait(false);
        return json is null ? [] : ParseEpisodes(json);
    }

    /// <summary>
    /// Titles by episode number for one season. Specials have no number on TVmaze, so in season 0
    /// they are numbered in airing order, as Jellyfin and TheTVDB usually do.
    /// </summary>
    public static IReadOnlyDictionary<int, string> SeasonTitles(IEnumerable<TvEpisode> episodes, int season)
    {
        var titles = new Dictionary<int, string>();
        var special = 0;
        foreach (var e in episodes)
        {
            if (e.IsSpecial || e.Number is null)
            {
                special++;
                if (season == 0) titles[special] = e.Name;
            }
            else if (e.Season == season && e.Number is { } n) titles.TryAdd(n, e.Name);
        }
        return titles;
    }

    private async Task<string?> GetAsync(string relative, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(new Uri(_base, relative), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new HttpRequestException("TVmaze is busy (too many requests). Try again in a few seconds.");
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"TVmaze answered {(int)response.StatusCode} {response.ReasonPhrase}.");
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    public static TvShow? ParseShow(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("id", out var id)) return null;
        int? year = r.TryGetProperty("premiered", out var p) && p.GetString() is { Length: >= 4 } d && int.TryParse(d[..4], out var y) ? y : null;
        string? imdb = r.TryGetProperty("externals", out var ex) && ex.ValueKind == JsonValueKind.Object
                       && ex.TryGetProperty("imdb", out var i) ? i.GetString() : null;
        return new TvShow(id.GetInt32(), r.GetProperty("name").GetString() ?? "", year, imdb,
            r.TryGetProperty("url", out var u) ? u.GetString() ?? CreditUrl : CreditUrl);
    }

    public static IReadOnlyList<TvEpisode> ParseEpisodes(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
        var list = new List<TvEpisode>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var season = e.TryGetProperty("season", out var s) && s.TryGetInt32(out var sv) ? sv : 0;
            int? number = e.TryGetProperty("number", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : null;
            var type = e.TryGetProperty("type", out var t) ? t.GetString() : "regular";
            var name = e.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "";
            int? runtime = e.TryGetProperty("runtime", out var rt) && rt.ValueKind == JsonValueKind.Number ? rt.GetInt32() : null;
            // Specials keep the season they aired in; EpisodeGuide moves them to season 0.
            var special = type is not "regular" && number is null;
            list.Add(new TvEpisode(season, special ? null : number, name, runtime, special));
        }
        return list;
    }

    [GeneratedRegex(@"^tt\d{5,10}$")]
    private static partial Regex ImdbIdPattern();
}
