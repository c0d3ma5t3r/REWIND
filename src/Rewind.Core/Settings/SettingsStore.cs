using System.Text.Json;

namespace Rewind.Core.Settings;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public SettingsStore(string? path = null)
    {
        Path = path ?? System.IO.Path.Combine(XdgPaths.RewindConfigDir, "settings.json");
    }

    public string Path { get; }

    /// <summary>Loads settings, falling back to defaults when the file is missing or unreadable.</summary>
    public AppSettings Load()
    {
        try
        {
            if (File.Exists(Path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path), Options) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return new AppSettings();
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
