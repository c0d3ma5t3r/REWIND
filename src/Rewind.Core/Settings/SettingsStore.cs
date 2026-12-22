using System.Reflection;
using System.Text.Json;

namespace Rewind.Core.Settings;

/// <summary>
/// Reads and writes ~/.config/rewind/settings.json. The file is outside the AppImage, so it is kept
/// across updates: a newer REWIND fills in defaults for settings it adds and ignores ones it dropped.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public SettingsStore(string? path = null)
    {
        Path = path ?? System.IO.Path.Combine(XdgPaths.RewindConfigDir, "settings.json");
    }

    public string Path { get; }

    /// <summary>What went wrong reading the file at the last <see cref="Load"/>, if anything (shown in the log).</summary>
    public string? LoadProblem { get; private set; }

    /// <summary>
    /// Loads settings. A setting that can't be read (say, a value an older REWIND doesn't know) keeps its
    /// default and the rest are still read; the file as it was is kept as <c>settings.json.bad</c> first,
    /// so nothing is lost when the settings are next saved. Defaults when the file is missing.
    /// </summary>
    public AppSettings Load()
    {
        LoadProblem = null;
        string text;
        try
        {
            if (!File.Exists(Path)) return new AppSettings();
            text = File.ReadAllText(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LoadProblem = $"Could not read {Path}: {ex.Message}";
            return new AppSettings();
        }

        try
        {
            return JsonSerializer.Deserialize<AppSettings>(text, Options) ?? new AppSettings();
        }
        catch (JsonException ex)
        {
            KeepCopy(text);
            var (settings, skipped) = LoadEachSetting(text);
            LoadProblem = $"Some settings in {Path} could not be read ({ex.Message}); "
                          + (skipped.Count > 0 ? $"{string.Join(", ", skipped)} went back to the default. " : "")
                          + $"The file as it was is kept as {Path}.bad.";
            return settings;
        }
    }

    /// <summary>Reads the settings one by one, so one bad value doesn't cost all the others.</summary>
    private static (AppSettings Settings, List<string> Skipped) LoadEachSetting(string text)
    {
        var settings = new AppSettings();
        var skipped = new List<string>();
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text); }
        catch (JsonException) { return (settings, ["all settings"]); }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (settings, ["all settings"]);
            var props = typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanWrite && p.CanRead)
                .ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var element in doc.RootElement.EnumerateObject())
            {
                if (!props.TryGetValue(element.Name, out var prop)) continue;
                try { prop.SetValue(settings, element.Value.Deserialize(prop.PropertyType, Options)); }
                catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException) { skipped.Add(element.Name); }
            }
        }
        return (settings, skipped);
    }

    private void KeepCopy(string text)
    {
        try { File.WriteAllText(Path + ".bad", text); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Writes to a temp file and renames it, so a crash never leaves half a settings file.</summary>
    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
        File.Move(tmp, Path, overwrite: true);
    }
}
