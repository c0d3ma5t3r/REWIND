namespace Rewind.Core.Storage;

public static class FreeSpace
{
    /// <summary>
    /// Free bytes on the filesystem that holds <paramref name="path"/> (or its nearest existing parent),
    /// or null when it cannot be told, for example on some network mounts.
    /// </summary>
    public static long? GetAvailableBytes(string path)
    {
        try
        {
            var dir = Path.GetFullPath(path);
            while (!Directory.Exists(dir))
            {
                var parent = Path.GetDirectoryName(dir);
                if (parent is null || parent == dir) return null;
                dir = parent;
            }

            var best = DriveInfo.GetDrives()
                .Where(d => IsUnder(dir, d.RootDirectory.FullName))
                .OrderByDescending(d => d.RootDirectory.FullName.Length)
                .FirstOrDefault();
            return best is { IsReady: true } ? best.AvailableFreeSpace : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static bool IsUnder(string path, string root)
    {
        root = root.TrimEnd('/');
        return root.Length == 0 || path == root || path.StartsWith(root + "/", StringComparison.Ordinal);
    }

    /// <summary>
    /// Formats a size in binary units labelled GB, MB and so on, the way MakeMKV and most Linux file
    /// managers show disc sizes, so the numbers match what MakeMKV prints.
    /// </summary>
    public static string Format(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        var u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{bytes} B" : v.ToString(v >= 100 ? "0" : "0.0", System.Globalization.CultureInfo.InvariantCulture) + " " + units[u];
    }
}
