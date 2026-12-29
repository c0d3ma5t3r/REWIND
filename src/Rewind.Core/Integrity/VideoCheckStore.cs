using System.Text.Json;

namespace Rewind.Core.Integrity;

/// <summary>
/// The latest check of each library file, so the Library can mark damaged files without checking them
/// again. A file whose size or time changed since (say, it was repaired or replaced) counts as unchecked.
/// Kept in ~/.local/state/rewind/video-checks.json.
/// </summary>
public sealed class VideoCheckStore
{
    private readonly string _path;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries;

    public sealed record Entry(VideoCheck Check, long Size, DateTime ModifiedUtc);

    public VideoCheckStore(string path)
    {
        _path = path;
        try
        {
            _entries = File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path)) ?? new()
                : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _entries = new();
        }
    }

    public static VideoCheckStore Default() => new(Path.Combine(Settings.XdgPaths.StateHome, "rewind", "video-checks.json"));

    /// <summary>Raised after a check is saved or forgotten, with the file's path.</summary>
    public event Action<string>? Changed;

    /// <summary>The file's latest check, or null when it was never checked or has changed since.</summary>
    public VideoCheck? Find(string path)
    {
        Entry? entry;
        lock (_gate) _entries.TryGetValue(path, out entry);
        if (entry is null) return null;
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length == entry.Size && info.LastWriteTimeUtc == entry.ModifiedUtc ? entry.Check : null;
        }
        catch (IOException) { return null; }
    }

    /// <summary>Records a check under the file's path, as the file is now.</summary>
    public void Save(VideoCheck check) => Save(check.Path, check);

    /// <summary>Records a check under another path: a file checked in the temp folder, then moved into the library.</summary>
    public void Save(string path, VideoCheck check)
    {
        FileInfo info;
        try { info = new FileInfo(path); }
        catch (IOException) { return; }
        if (!info.Exists) return;
        lock (_gate)
        {
            _entries[path] = new Entry(check with { Path = path }, info.Length, info.LastWriteTimeUtc);
            Write();
        }
        Changed?.Invoke(path);
    }

    public void Forget(string path)
    {
        lock (_gate)
        {
            if (!_entries.Remove(path)) return;
            Write();
        }
        Changed?.Invoke(path);
    }

    /// <summary>Saved files whose latest check found damage.</summary>
    public IReadOnlyList<VideoCheck> Damaged()
    {
        List<string> paths;
        lock (_gate) paths = _entries.Where(e => !e.Value.Check.IsClean).Select(e => e.Key).ToList();
        return paths.Select(Find).OfType<VideoCheck>().Where(c => !c.IsClean).ToList();
    }

    private void Write()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_entries));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
