using Rewind.Core.Settings;

namespace Rewind.Core.Keys;

/// <summary>State of a KEYDB.cfg file: where it is, how many disc entries it has, and its age.</summary>
public sealed record KeyDbStatus(string Path, bool Exists, int Entries, DateTime? LastWriteUtc);

/// <summary>State of the MakeMKV registration key in ~/.MakeMKV/settings.conf.</summary>
public sealed record MakeMkvKeyStatus(bool HasKey, string SettingsPath);

/// <summary>
/// Reads the key files MakeMKV and libaacs use. The KEYDB.cfg download itself comes with the
/// Updates milestone.
/// </summary>
public static class KeyFiles
{
    public static string MakeMkvDir => Path.Combine(XdgPaths.Home, ".MakeMKV");

    public static string MakeMkvKeyDb => Path.Combine(MakeMkvDir, "KEYDB.cfg");

    public static string AacsKeyDb => Path.Combine(XdgPaths.ConfigHome, "aacs", "KEYDB.cfg");

    public static KeyDbStatus ReadKeyDb(string path)
    {
        if (!File.Exists(path)) return new KeyDbStatus(path, false, 0, null);
        var entries = 0;
        try
        {
            // Disc entries start with the disc id: "0x<40 hex digits> = Title | ...".
            entries = File.ReadLines(path).Count(l => l.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && l.Contains('='));
        }
        catch (IOException)
        {
        }
        return new KeyDbStatus(path, true, entries, File.GetLastWriteTimeUtc(path));
    }

    public static MakeMkvKeyStatus ReadMakeMkvKey(string? settingsPath = null)
    {
        settingsPath ??= Path.Combine(MakeMkvDir, "settings.conf");
        var values = ReadMakeMkvSettings(settingsPath);
        return new MakeMkvKeyStatus(!string.IsNullOrWhiteSpace(values.GetValueOrDefault("app_Key")), settingsPath);
    }

    /// <summary>Parses MakeMKV's settings.conf, whose lines look like <c>app_Key = "T-..."</c>.</summary>
    public static IReadOnlyDictionary<string, string> ReadMakeMkvSettings(string path)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(path)) return values;
        try
        {
            foreach (var raw in File.ReadLines(path))
            {
                var line = raw.Trim();
                if (line.StartsWith('#')) continue;
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                values[line[..eq].Trim()] = line[(eq + 1)..].Trim().Trim('"');
            }
        }
        catch (IOException)
        {
        }
        return values;
    }
}
