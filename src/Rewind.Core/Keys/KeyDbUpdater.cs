using System.IO.Compression;
using System.Text;

namespace Rewind.Core.Keys;

public sealed record KeyDbUpdateResult(int Entries, IReadOnlyList<string> InstalledTo);

/// <summary>
/// Downloads the community KEYDB.cfg from the FindVUK Online Database and installs it where MakeMKV
/// (~/.MakeMKV/KEYDB.cfg) and libaacs (~/.config/aacs/KEYDB.cfg) look for it. The download is checked
/// for the KEYDB format before it replaces anything, and the old file is kept as KEYDB.cfg.bak.
/// </summary>
public sealed class KeyDbUpdater(HttpClient http, IReadOnlyList<string>? targets = null)
{
    public const int MinimumEntries = 1000;

    public static Uri DownloadUri(string language = "eng") =>
        new($"https://fvonline-db.bplaced.net/fv_download.php?lang={Uri.EscapeDataString(language)}");

    private readonly IReadOnlyList<string> _targets = targets ?? [KeyFiles.MakeMkvKeyDb, KeyFiles.AacsKeyDb];

    public async Task<KeyDbUpdateResult> UpdateAsync(string language = "eng", CancellationToken cancellationToken = default)
    {
        var bytes = await http.GetByteArrayAsync(DownloadUri(language), cancellationToken).ConfigureAwait(false);
        var text = Extract(bytes);
        var entries = CountEntries(text);
        if (entries < MinimumEntries)
            throw new InvalidDataException($"The FindVUK download does not look like a KEYDB.cfg ({entries} disc entries).");

        var installed = new List<string>();
        foreach (var target in _targets)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var tmp = target + ".rewind-tmp";
            await File.WriteAllTextAsync(tmp, text, cancellationToken).ConfigureAwait(false);
            if (File.Exists(target)) File.Copy(target, target + ".bak", overwrite: true);
            File.Move(tmp, target, overwrite: true);
            installed.Add(target);
        }
        return new KeyDbUpdateResult(entries, installed);
    }

    /// <summary>The download is either the plain file or a zip holding keydb.cfg.</summary>
    internal static string Extract(byte[] bytes)
    {
        if (bytes.Length > 4 && bytes[0] == 'P' && bytes[1] == 'K')
        {
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            var entry = zip.Entries.FirstOrDefault(e => e.Name.Equals("keydb.cfg", StringComparison.OrdinalIgnoreCase))
                        ?? zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException("The FindVUK zip has no keydb.cfg.");
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            return reader.ReadToEnd();
        }
        return Encoding.UTF8.GetString(bytes);
    }

    internal static int CountEntries(string text) =>
        text.Split('\n').Count(l => l.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && l.Contains('='));
}
