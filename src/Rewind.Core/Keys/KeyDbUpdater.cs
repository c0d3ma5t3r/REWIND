using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Rewind.Core.Keys;

/// <param name="Changed">True when the download differed from the installed file and was installed.</param>
/// <param name="OldSha256">SHA-256 of the file that was installed before, or null if there was none.</param>
/// <param name="NewSha256">SHA-256 of the downloaded (and now installed) KEYDB.cfg.</param>
public sealed record KeyDbUpdateResult(bool Changed, int Entries, string? OldSha256, string NewSha256, IReadOnlyList<string> InstalledTo);

/// <summary>
/// Keeps KEYDB.cfg current from the English file of the FindVUK Online Database. Each download is
/// hashed with SHA-256 and compared with the installed file: it replaces the installed file only when
/// the hashes differ and the download passes the KEYDB format check. It goes where MakeMKV
/// (~/.MakeMKV/KEYDB.cfg) and libaacs (~/.config/aacs/KEYDB.cfg) look, and the old file is kept as
/// KEYDB.cfg.bak.
/// </summary>
public sealed class KeyDbUpdater(HttpClient http, IReadOnlyList<string>? targets = null)
{
    public const int MinimumEntries = 1000;

    /// <summary>The English KEYDB.cfg, the largest FindVUK file (other languages only change titles).</summary>
    public static readonly Uri EnglishDownload = new("https://fvonline-db.bplaced.net/fv_download.php?lang=eng");

    private readonly IReadOnlyList<string> _targets = targets ?? [KeyFiles.MakeMkvKeyDb, KeyFiles.AacsKeyDb];

    public async Task<KeyDbUpdateResult> UpdateAsync(CancellationToken cancellationToken = default)
    {
        var download = await http.GetByteArrayAsync(EnglishDownload, cancellationToken).ConfigureAwait(false);
        var file = Extract(download);
        var text = Encoding.UTF8.GetString(file);
        var entries = CountEntries(text);
        if (entries < MinimumEntries || !text.Contains("| D |", StringComparison.Ordinal))
            throw new InvalidDataException($"The FindVUK download does not look like a KEYDB.cfg ({entries} disc entries).");

        var newSha = Sha256(file);
        var oldSha = _targets.Select(Sha256OfFile).FirstOrDefault(h => h is not null);
        var stale = _targets.Where(t => Sha256OfFile(t) != newSha).ToList();
        if (stale.Count == 0)
            return new KeyDbUpdateResult(false, entries, oldSha, newSha, Array.Empty<string>());

        foreach (var target in stale)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var tmp = target + ".rewind-tmp";
            await File.WriteAllBytesAsync(tmp, file, cancellationToken).ConfigureAwait(false);
            if (Sha256OfFile(tmp) != newSha)
            {
                File.Delete(tmp);
                throw new IOException($"Writing {target} failed its SHA-256 check.");
            }
            if (File.Exists(target)) File.Copy(target, target + ".bak", overwrite: true);
            File.Move(tmp, target, overwrite: true);
        }
        return new KeyDbUpdateResult(true, entries, oldSha, newSha, stale);
    }

    public static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static string? Sha256OfFile(string path)
    {
        if (!File.Exists(path)) return null;
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>The download is either the plain file or a zip holding keydb.cfg.</summary>
    internal static byte[] Extract(byte[] bytes)
    {
        if (bytes.Length <= 4 || bytes[0] != 'P' || bytes[1] != 'K') return bytes;
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var entry = zip.Entries.FirstOrDefault(e => e.Name.Equals("keydb.cfg", StringComparison.OrdinalIgnoreCase))
                    ?? zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException("The FindVUK zip has no keydb.cfg.");
        using var ms = new MemoryStream();
        using (var s = entry.Open()) s.CopyTo(ms);
        return ms.ToArray();
    }

    internal static int CountEntries(string text) =>
        text.Split('\n').Count(l => l.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && l.Contains('='));
}
