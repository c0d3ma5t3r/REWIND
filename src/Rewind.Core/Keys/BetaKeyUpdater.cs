using System.Text.RegularExpressions;

namespace Rewind.Core.Keys;

public sealed record BetaKeyResult(bool Changed, string? Key, string? ValidUntil);

/// <summary>
/// Keeps MakeMKV's free beta key current. GuinpinSoft posts the key for public use on the MakeMKV
/// forum and replaces it about every 60 days; this reads that post and writes the key into
/// ~/.MakeMKV/settings.conf as app_Key when it differs.
/// </summary>
public sealed partial class BetaKeyUpdater(HttpClient http, string? settingsPath = null)
{
    public static readonly Uri ForumPost = new("https://forum.makemkv.com/forum/viewtopic.php?t=1053");

    private readonly string _settingsPath = settingsPath ?? MakeMkvSettingsFile.DefaultPath;

    public async Task<BetaKeyResult> UpdateAsync(CancellationToken cancellationToken = default)
    {
        var html = await http.GetStringAsync(ForumPost, cancellationToken).ConfigureAwait(false);
        var (key, validUntil) = Parse(html);
        if (key is null)
            throw new InvalidOperationException("The MakeMKV forum post did not contain a beta key.");

        var current = KeyFiles.ReadMakeMkvSettings(_settingsPath).GetValueOrDefault("app_Key");
        if (current == key) return new BetaKeyResult(false, key, validUntil);

        // Keep a key the user bought: registered keys are not "T-" beta keys.
        if (!string.IsNullOrEmpty(current) && !current.StartsWith("T-", StringComparison.Ordinal))
            return new BetaKeyResult(false, current, null);

        MakeMkvSettingsFile.SetValue(_settingsPath, "app_Key", key);
        return new BetaKeyResult(true, key, validUntil);
    }

    /// <summary>Finds the key (the first <c>T-…</c> code block) and its "valid until" text in the post.</summary>
    public static (string? Key, string? ValidUntil) Parse(string html)
    {
        var m = CodeBlockKey().Match(html);
        if (!m.Success) m = BareKey().Match(html);
        var until = ValidUntil().Match(html);
        return (m.Success ? m.Groups[1].Value : null,
                until.Success ? until.Groups[1].Value.Trim() : null);
    }

    [GeneratedRegex(@"<code[^>]*>\s*(T-[A-Za-z0-9@_]{40,})\s*</code>")]
    private static partial Regex CodeBlockKey();

    [GeneratedRegex(@"\b(T-[A-Za-z0-9@_]{40,})")]
    private static partial Regex BareKey();

    [GeneratedRegex(@"valid until ([^<\n.]{3,40})", RegexOptions.IgnoreCase)]
    private static partial Regex ValidUntil();
}
