using System.Globalization;
using System.Text.Json;
using Rewind.Core.Discs;

namespace Rewind.Core.Ripping;

/// <summary>
/// Discs REWIND has read, by a fingerprint of their label and title lengths, so auto-rip can notice the
/// same disc inserted twice. Kept in ~/.local/state/rewind/ripped-discs.json (newest 2,000).
/// </summary>
public sealed class RipHistory
{
    private const int Keep = 2000;
    private readonly string _path;
    private readonly object _gate = new();
    private List<Entry> _entries;

    public sealed record Entry(string Fingerprint, string Name, DateTimeOffset At);

    public RipHistory(string path)
    {
        _path = path;
        try { _entries = File.Exists(path) ? JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path)) ?? [] : []; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { _entries = []; }
    }

    public static RipHistory Default() => new(Path.Combine(Settings.XdgPaths.StateHome, "rewind", "ripped-discs.json"));

    /// <summary>The label, then each title's length in seconds and size: the same pressing gives the same string.</summary>
    public static string Fingerprint(DiscInfo disc) =>
        (disc.VolumeLabel ?? disc.Name ?? "") + "|" + string.Join(',', disc.Titles.OrderBy(t => t.Id)
            .Select(t => string.Create(CultureInfo.InvariantCulture, $"{(long)t.Duration.TotalSeconds}:{t.SizeBytes}")));

    public Entry? Find(DiscInfo disc)
    {
        var fp = Fingerprint(disc);
        lock (_gate) return _entries.LastOrDefault(e => e.Fingerprint == fp);
    }

    public void Add(DiscInfo disc)
    {
        lock (_gate)
        {
            _entries.Add(new Entry(Fingerprint(disc), disc.DisplayName, DateTimeOffset.Now));
            if (_entries.Count > Keep) _entries.RemoveRange(0, _entries.Count - Keep);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllText(_path, JsonSerializer.Serialize(_entries));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
