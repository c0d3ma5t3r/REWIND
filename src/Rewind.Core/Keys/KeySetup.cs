using Rewind.Core.Settings;

namespace Rewind.Core.Keys;

/// <summary>What the start-up key check did, for the sidebar and the log.</summary>
public sealed record KeySetupReport(string? BetaKey, string? KeyDb, IReadOnlyList<string> Errors);

/// <summary>
/// Runs at start-up and from Settings: refreshes the MakeMKV beta key (at most once a day) and
/// KEYDB.cfg (when missing or older than the configured age), so no manual steps are needed.
/// </summary>
public sealed class KeySetup(HttpClient http, AppSettings settings)
{
    public async Task<KeySetupReport> RunAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        string? beta = null, keydb = null;
        var errors = new List<string>();
        var now = DateTime.UtcNow;

        if (settings.AutoUpdateBetaKey || force)
        {
            var due = force || settings.LastBetaKeyCheckUtc is not { } last || now - last > TimeSpan.FromHours(20)
                      || !KeyFiles.ReadMakeMkvKey().HasKey;
            if (due)
            {
                try
                {
                    var r = await new BetaKeyUpdater(http).UpdateAsync(cancellationToken).ConfigureAwait(false);
                    settings.LastBetaKeyCheckUtc = now;
                    if (r.ValidUntil is not null) settings.BetaKeyValidUntil = r.ValidUntil;
                    beta = r.Changed ? "Installed the current MakeMKV beta key" : "MakeMKV key is current";
                    if (r.ValidUntil is { } until) beta += $" (valid until {until})";
                }
                catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException or TaskCanceledException)
                {
                    errors.Add($"Beta key update failed: {ex.Message}");
                }
            }
        }

        if (settings.AutoUpdateKeyDb || force)
        {
            var due = force || settings.LastKeyDbCheckUtc is not { } lastDb || now - lastDb > TimeSpan.FromHours(20)
                      || !KeyFiles.ReadKeyDb(KeyFiles.MakeMkvKeyDb).Exists;
            if (due)
            {
                try
                {
                    var r = await new KeyDbUpdater(http).UpdateAsync(cancellationToken).ConfigureAwait(false);
                    settings.LastKeyDbCheckUtc = now;
                    if (r.Changed || settings.KeyDbSha256 != r.NewSha256)
                    {
                        settings.KeyDbSha256 = r.NewSha256;
                        settings.KeyDbChangedUtc = now;
                    }
                    keydb = r.Changed
                        ? $"KEYDB.cfg updated: {r.Entries:N0} discs, SHA-256 {Short(r.OldSha256)} → {Short(r.NewSha256)}"
                        : $"KEYDB.cfg is the latest ({r.Entries:N0} discs, SHA-256 {Short(r.NewSha256)})";
                }
                catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or TaskCanceledException)
                {
                    errors.Add($"KEYDB.cfg update failed: {ex.Message}");
                }
            }
        }

        return new KeySetupReport(beta, keydb, errors);
    }

    private static string Short(string? sha) => sha is null ? "none" : sha[..12];

    public static HttpClient CreateHttpClient(string version)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"REWIND/{version} (+Linux Blu-ray app)");
        return http;
    }
}
