using System.Text.Json;
using Rewind.Core.Settings;

namespace Rewind.Core.Subtitles;

/// <summary>
/// The user's own OpenSubtitles.com API key, and optionally their login, which raises the daily downloads.
/// Kept apart from settings.json, in a file only the user can read, so settings can be shared safely.
/// </summary>
public sealed record OpenSubtitlesAccount(string ApiKey = "", string UserName = "", string Password = "")
{
    public static string DefaultPath => Path.Combine(XdgPaths.RewindConfigDir, "opensubtitles.json");

    public bool HasKey => !string.IsNullOrWhiteSpace(ApiKey);

    public bool HasLogin => !string.IsNullOrWhiteSpace(UserName) && Password.Length > 0;

    /// <summary>Never prints the key or password.</summary>
    public override string ToString() => HasKey ? "OpenSubtitles account" : "no OpenSubtitles account";

    public static OpenSubtitlesAccount Load(string? path = null)
    {
        try { return JsonSerializer.Deserialize<OpenSubtitlesAccount>(File.ReadAllText(path ?? DefaultPath)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        if (this == new OpenSubtitlesAccount())
        {
            File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.Delete(tmp);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var file = new FileStream(tmp, options)) JsonSerializer.Serialize(file, this);
        File.Move(tmp, path, overwrite: true);
    }
}
