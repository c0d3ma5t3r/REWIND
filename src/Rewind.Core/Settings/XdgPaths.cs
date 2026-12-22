namespace Rewind.Core.Settings;

public static class XdgPaths
{
    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string ConfigHome =>
        NonEmpty(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")) ?? Path.Combine(Home, ".config");

    public static string DataHome =>
        NonEmpty(Environment.GetEnvironmentVariable("XDG_DATA_HOME")) ?? Path.Combine(Home, ".local", "share");

    public static string CacheHome =>
        NonEmpty(Environment.GetEnvironmentVariable("XDG_CACHE_HOME")) ?? Path.Combine(Home, ".cache");

    public static string StateHome =>
        NonEmpty(Environment.GetEnvironmentVariable("XDG_STATE_HOME")) ?? Path.Combine(Home, ".local", "state");

    public static string RewindConfigDir => Path.Combine(ConfigHome, "rewind");

    /// <summary>The user's Videos folder from user-dirs.dirs, or ~/Videos.</summary>
    public static string Videos
    {
        get
        {
            var dirs = Path.Combine(ConfigHome, "user-dirs.dirs");
            try
            {
                if (File.Exists(dirs))
                {
                    foreach (var line in File.ReadLines(dirs))
                    {
                        if (!line.StartsWith("XDG_VIDEOS_DIR=", StringComparison.Ordinal)) continue;
                        var v = line["XDG_VIDEOS_DIR=".Length..].Trim('"').Replace("$HOME", Home, StringComparison.Ordinal);
                        if (v.Length > 0) return v;
                    }
                }
            }
            catch (IOException)
            {
            }
            return Path.Combine(Home, "Videos");
        }
    }

    private static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
