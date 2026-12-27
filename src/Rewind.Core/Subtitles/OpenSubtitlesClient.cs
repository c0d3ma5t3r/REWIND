using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Rewind.Core.Metadata;
using Rewind.Core.Naming;

namespace Rewind.Core.Subtitles;

/// <summary>Known subtitles can't be fetched now (no key, daily limit, no network), with the reason to show.</summary>
public sealed class SubtitleSourceException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The user name or password was turned down; the key alone may still work.</summary>
    public bool LoginRefused { get; init; }
}

/// <summary>Where the known subtitles of an episode come from.</summary>
public interface IKnownSubtitles
{
    /// <summary>
    /// An episode's English subtitles as SubRip text, or null when there are none.
    /// <paramref name="version"/> 1 asks for another upload than 0, in case that one was filed wrongly.
    /// </summary>
    Task<string?> GetAsync(SeriesName series, EpisodeSlot episode, int version = 0, CancellationToken cancellationToken = default);
}

/// <summary>
/// Known subtitles from the OpenSubtitles.com REST API, with the user's own API key. Every file is kept in
/// ~/.cache/rewind/subtitles, so an episode costs one of the day's downloads only once.
/// </summary>
public sealed class OpenSubtitlesClient(HttpClient http, Func<OpenSubtitlesAccount> account, string appVersion, string? cacheFolder = null, Uri? baseUri = null) : IKnownSubtitles
{
    public const string KeyUrl = "https://www.opensubtitles.com/consumers";

    private const int LargestFile = 4 << 20;

    private readonly Uri _base = baseUri ?? new Uri("https://api.opensubtitles.com/api/v1/");
    private readonly string _cache = cacheFolder ?? Path.Combine(Settings.XdgPaths.CacheHome, "rewind", "subtitles");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _last = DateTimeOffset.MinValue;

    // The login token and the server it belongs to, for the account it was made with.
    private (OpenSubtitlesAccount Account, string Token, Uri Base)? _session;

    /// <summary>An account whose login was turned down: it is not tried again until it is changed or tested.</summary>
    private OpenSubtitlesAccount? _refused;

    /// <summary>One subtitle upload in the search results.</summary>
    internal sealed record Upload(long FileId, int Downloads, int? Season, int? Episode, string Title, long? ParentImdb, string ParentTitle);

    public async Task<string?> GetAsync(SeriesName series, EpisodeSlot episode, int version = 0, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var path = CachePath(series, episode, version);
            if (File.Exists(path)) return await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);

            var uploads = await SearchAsync(series, episode, cancellationToken).ConfigureAwait(false);
            if (uploads.Count <= version) return null;
            var text = await DownloadAsync(uploads[version].FileId, cancellationToken).ConfigureAwait(false);

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path + ".tmp", text, cancellationToken).ConfigureAwait(false);
            File.Move(path + ".tmp", path, overwrite: true);
            return text;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or UnauthorizedAccessException
                                   || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new SubtitleSourceException($"Could not get subtitles from OpenSubtitles: {ex.Message}", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Checks the key and login, for Settings. Returns what to show when they work.</summary>
    public async Task<string> TestAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _session = null;
            _refused = null;
            string? refused = null;
            if (account().HasLogin)
            {
                try
                {
                    var allowed = await LoginAsync(cancellationToken).ConfigureAwait(false);
                    return allowed is { } n ? $"Signed in to OpenSubtitles: {n} downloads a day." : "Signed in to OpenSubtitles.";
                }
                catch (SubtitleSourceException ex) when (ex.LoginRefused) { refused = ex.Message; }
            }
            using var _ = await SendAsync(HttpMethod.Get, "infos/formats", null, cancellationToken).ConfigureAwait(false);
            return refused is null
                ? "The OpenSubtitles API key works. Signing in is optional and gives more downloads a day."
                : $"The API key works, so episodes are checked, with fewer downloads a day. {refused}";
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new SubtitleSourceException($"Could not reach OpenSubtitles: {ex.Message}", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    private string CachePath(SeriesName series, EpisodeSlot episode, int version)
    {
        var show = series.ImdbId ?? JellyfinNamer.Clean(series.Title);
        // Specials are numbered differently everywhere, so theirs go by title.
        var name = episode.IsSpecial ? "Special " + JellyfinNamer.Clean(episode.Title) : episode.Code;
        return Path.Combine(_cache, show, name + (version > 0 ? $" ({version + 1})" : "") + ".srt");
    }

    private async Task<IReadOnlyList<Upload>> SearchAsync(SeriesName series, EpisodeSlot episode, CancellationToken ct)
    {
        var parent = ImdbNumber(series.ImdbId);
        if (!episode.IsSpecial)
        {
            var byNumber = Common();
            byNumber["season_number"] = episode.Season.ToString(CultureInfo.InvariantCulture);
            byNumber["episode_number"] = episode.Episode.ToString(CultureInfo.InvariantCulture);
            if (parent is { } p) byNumber["parent_imdb_id"] = p.ToString(CultureInfo.InvariantCulture);
            else byNumber["query"] = series.Title;
            var found = await FindAsync(byNumber, ct).ConfigureAwait(false);
            // Sites sometimes number a season differently: a hit under another title is another episode.
            var hits = found.Where(u => u.Season == episode.Season && u.Episode == episode.Episode && IsSeries(u, series, parent) && !IsOtherTitle(u.Title, episode.Title)).ToList();
            if (hits.Count > 0) return hits;
        }
        if (Squash(episode.Title).Length < 3) return [];
        var byTitle = Common();
        byTitle["query"] = $"{series.Title} {episode.Title}";
        return (await FindAsync(byTitle, ct).ConfigureAwait(false))
            .Where(u => IsSeries(u, series, parent) && Squash(u.Title).EndsWith(Squash(episode.Title), StringComparison.Ordinal)).ToList();

        static SortedDictionary<string, string> Common() => new(StringComparer.Ordinal)
        {
            ["languages"] = "en", ["ai_translated"] = "exclude", ["machine_translated"] = "exclude", ["foreign_parts_only"] = "exclude",
        };
    }

    private async Task<IReadOnlyList<Upload>> FindAsync(SortedDictionary<string, string> query, CancellationToken ct)
    {
        // Sorted, lower-case parameters: anything else is answered with a redirect.
        var url = "subtitles?" + string.Join('&', query.Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value.ToLowerInvariant()).Replace("%20", "+", StringComparison.Ordinal)}"));
        using var doc = await SendAsync(HttpMethod.Get, url, null, ct).ConfigureAwait(false);
        return ParseSearch(doc.RootElement);
    }

    /// <summary>Uploads with one file, most downloaded first, since those are most often right and complete.</summary>
    internal static IReadOnlyList<Upload> ParseSearch(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return [];
        var list = new List<Upload>();
        foreach (var item in data.EnumerateArray())
        {
            if (!item.TryGetProperty("attributes", out var a) || !a.TryGetProperty("files", out var files)
                || files.ValueKind != JsonValueKind.Array || files.GetArrayLength() != 1 || Number(files[0], "file_id") is not { } file) continue;
            var feature = a.TryGetProperty("feature_details", out var f) ? f : default;
            var title = Text(feature, "title");
            list.Add(new Upload(file, (int)(Number(a, "download_count") ?? 0), (int?)Number(feature, "season_number"), (int?)Number(feature, "episode_number"),
                title.Length > 0 ? title : Text(feature, "movie_name"), Number(feature, "parent_imdb_id"), Text(feature, "parent_title")));
        }
        return list.OrderByDescending(u => u.Downloads).ToList();
    }

    private static bool IsSeries(Upload u, SeriesName series, long? parent)
    {
        if (parent is not null && u.ParentImdb is not null) return u.ParentImdb == parent;
        var name = Squash(series.Title);
        // A special may be filed as a movie of its own: "Doctor Who: The Day of the Doctor".
        return u.ParentTitle.Length > 0 ? Squash(u.ParentTitle) == name : Squash(u.Title).StartsWith(name, StringComparison.Ordinal);
    }

    /// <summary>Both titles are real names and neither holds the other ("Episode #1.4" names nothing).</summary>
    private static bool IsOtherTitle(string found, string? expected)
    {
        string a = Squash(found), b = Squash(expected);
        if (a.Length < 3 || b.Length < 3 || a.StartsWith("episode", StringComparison.Ordinal) || b.StartsWith("episode", StringComparison.Ordinal)) return false;
        if (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal)) return false;
        // Spelling and word order vary ("Part One", "Pt. 1"): only titles without a longer word in common differ.
        static HashSet<string> Long(string? t) => DialogueMatcher.Words(t ?? "").Where(w => w.Length >= 4).ToHashSet();
        return !Long(found).Overlaps(Long(expected));
    }

    private static string Squash(string? s) =>
        s is null ? "" : string.Concat(s.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static long? ImdbNumber(string? id) =>
        id is { Length: > 2 } && long.TryParse(id.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    private async Task<string> DownloadAsync(long fileId, CancellationToken ct)
    {
        if (account() is { HasLogin: true } a && _session?.Account != a && _refused != a)
        {
            // The key alone allows a few downloads a day.
            try { await LoginAsync(ct).ConfigureAwait(false); }
            catch (SubtitleSourceException ex) when (ex.LoginRefused) { }
        }
        using var doc = await SendAsync(HttpMethod.Post, "download", new { file_id = fileId, sub_format = "srt" }, ct).ConfigureAwait(false);
        if (!Uri.TryCreate(Text(doc.RootElement, "link"), UriKind.Absolute, out var link) || (link.Scheme != Uri.UriSchemeHttps && !link.IsLoopback))
            throw new SubtitleSourceException("OpenSubtitles gave no download link. " + Text(doc.RootElement, "message"));

        // The link is temporary and needs no key: none is sent.
        using var response = await http.GetAsync(link, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var text = new MemoryStream();
        var buffer = new byte[1 << 16];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            text.Write(buffer, 0, read);
            if (text.Length > LargestFile) throw new SubtitleSourceException("OpenSubtitles sent a file too large to be subtitles.");
        }
        return System.Text.Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length);
    }

    /// <summary>Signs in; returns the downloads allowed per day when the answer says.</summary>
    private async Task<int?> LoginAsync(CancellationToken ct)
    {
        _session = null;
        var a = account();
        using var doc = await LoginAnswerAsync(a, ct).ConfigureAwait(false);
        var root = doc.RootElement;
        var token = Text(root, "token");
        if (token.Length == 0) throw new SubtitleSourceException("OpenSubtitles didn't accept the user name and password.");
        // VIP accounts get their own server. The token goes only to OpenSubtitles.
        var host = Text(root, "base_url");
        var server = host.EndsWith(".opensubtitles.com", StringComparison.OrdinalIgnoreCase) && Uri.CheckHostName(host) == UriHostNameType.Dns
            ? new Uri($"https://{host}/api/v1/") : _base;
        _session = (a, token, server);
        return root.TryGetProperty("user", out var user) ? (int?)Number(user, "allowed_downloads") : null;
    }

    private async Task<JsonDocument> LoginAnswerAsync(OpenSubtitlesAccount a, CancellationToken ct)
    {
        try { return await SendAsync(HttpMethod.Post, "login", new { username = a.UserName.Trim(), password = a.Password }, ct).ConfigureAwait(false); }
        catch (SubtitleSourceException ex) when (ex.LoginRefused)
        {
            _refused = a;
            throw;
        }
    }

    /// <summary>Why a login was turned down. An email address instead of the user name is answered with a plain 400.</summary>
    private static string LoginProblem(string userName, string said) =>
        "OpenSubtitles didn't accept the login. "
        + (userName.Contains('@', StringComparison.Ordinal)
            ? "Type your opensubtitles.com user name, not your email address."
            : "Check the user name and password of your opensubtitles.com account (an opensubtitles.org login may not work).")
        + (said.Length > 0 ? $" It said: \"{said}\"" : "");

    /// <summary>The service's own words about an error ("message", or "errors"), short enough to show; empty when there are none.</summary>
    private static async Task<string> SaidAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            if (response.Content.Headers.ContentLength > 1 << 16) return "";
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var said = Text(doc.RootElement, "message");
            if (said.Length == 0 && doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
                said = string.Join(" ", errors.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()));
            said = string.Join(' ', said.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return said.Length > 200 ? said[..200] + "…" : said;
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or IOException) { return ""; }
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var a = account();
        if (!a.HasKey) throw new SubtitleSourceException("Add your OpenSubtitles API key in Settings to check episodes by their subtitles.");

        // The API takes a few requests a second at most, and one login.
        var wait = _last + TimeSpan.FromMilliseconds(path == "login" ? 1000 : 300) - DateTimeOffset.UtcNow;
        if (wait > TimeSpan.Zero && !_base.IsLoopback) await Task.Delay(wait, ct).ConfigureAwait(false);
        _last = DateTimeOffset.UtcNow;

        var session = _session is { } s && s.Account == a ? _session : null;
        using var request = new HttpRequestMessage(method, new Uri(session?.Base ?? _base, path));
        request.Headers.Add("Api-Key", a.ApiKey.Trim());
        request.Headers.TryAddWithoutValidation("User-Agent", $"REWIND v{appVersion}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (session is { } on) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", on.Token);
        if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, new MediaTypeHeaderValue("application/json"));

        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            // A token lasts a day: the next request signs in again.
            if (response.StatusCode == HttpStatusCode.Unauthorized) _session = null;
            var said = await SaidAsync(response, ct).ConfigureAwait(false);
            if (path == "login" && response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
                throw new SubtitleSourceException(LoginProblem(a.UserName, said)) { LoginRefused = true };
            throw new SubtitleSourceException((response.StatusCode, path) switch
            {
                (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, _) => "OpenSubtitles didn't accept the API key or login. Check them in Settings.",
                (HttpStatusCode.NotAcceptable, _) => "Today's OpenSubtitles downloads are used up. Check this disc again tomorrow.",
                (HttpStatusCode.TooManyRequests, _) => "OpenSubtitles is busy or the daily limit is reached. Check this disc again later.",
                _ => $"OpenSubtitles answered {(int)response.StatusCode} {response.ReasonPhrase}." + (said.Length > 0 ? $" It said: \"{said}\"" : ""),
            });
        }
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
    }

    private static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static long? Number(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        return v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var t) ? t : null;
    }
}
