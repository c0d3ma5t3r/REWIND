namespace Rewind.Core.Keys;

/// <summary>Edits MakeMKV's settings.conf (lines like <c>app_Key = "T-..."</c>), keeping every other line.</summary>
public static class MakeMkvSettingsFile
{
    public static string DefaultPath => Path.Combine(KeyFiles.MakeMkvDir, "settings.conf");

    /// <summary>Sets one value, adding the line if it is missing. Writes to a temp file, then renames.</summary>
    public static void SetValue(string path, string key, string value)
    {
        var line = $"{key} = \"{value.Replace("\"", string.Empty)}\"";
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : ["#", "# MakeMKV settings file, written by MakeMKV v1.x", "#", ""];
        var index = lines.FindIndex(l => l.TrimStart().StartsWith(key, StringComparison.Ordinal)
                                         && l.TrimStart()[key.Length..].TrimStart().StartsWith('='));
        if (index >= 0) lines[index] = line;
        else lines.Add(line);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".rewind-tmp";
        File.WriteAllLines(tmp, lines);
        File.Move(tmp, path, overwrite: true);
    }
}
