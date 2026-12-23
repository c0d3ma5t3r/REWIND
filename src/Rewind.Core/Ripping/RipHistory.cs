using System.Globalization;
using System.Text.Json;
using Rewind.Core.Discs;

namespace Rewind.Core.Ripping;

/// <summary>What <see cref="RipHistory.Check"/> found about a disc inserted again.</summary>
public enum RipHistoryStatus
{
    /// <summary>Not read before, or its files are gone: rip it.</summary>
    Rip,
    /// <summary>Read before and every saved file is still there.</summary>
    StillSaved,
    /// <summary>Read before, and its files wait on the review list.</summary>
    WaitingForReview,
    /// <summary>Read before, but its library folder can't be reached (say, an unmounted NAS), so it can't be told.</summary>
    LibraryUnreachable,
}

public sealed record RipHistoryCheck(RipHistoryStatus Status, RipHistory.Entry? Entry = null, int Missing = 0);

/// <summary>
/// Discs REWIND has read, by a fingerprint of their label and title lengths, and the files each one saved,
/// so auto-rip can notice the same disc inserted twice, and rip it again once its files are deleted.
/// Kept in ~/.local/state/rewind/ripped-discs.json (newest 2,000).
/// </summary>
public sealed class RipHistory
{
    private const int Keep = 2000;
    private readonly string _path;
    private readonly object _gate = new();
    private readonly List<Entry> _entries;

    /// <param name="JobId">The rip that read it, so its saved files can be added when they are saved.</param>
    /// <param name="Files">The files it saved; null while they wait on the review list (or for entries from before 0.12.2).</param>
    /// <param name="Roots">The library folders it saved into, to tell an unreachable folder from deleted files.</param>
    public sealed record Entry(string Fingerprint, string Name, DateTimeOffset At,
        string? JobId = null, IReadOnlyList<string>? Files = null, IReadOnlyList<string>? Roots = null);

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

    /// <summary>
    /// Whether a disc should be ripped. It is skipped only while everything it saved is still there (or
    /// waits on the review list); a disc whose files were deleted, even some of them, is ripped again.
    /// </summary>
    /// <param name="isWaiting">Whether a rip with this id still waits on the review list.</param>
    public RipHistoryCheck Check(DiscInfo disc, Func<string, bool> isWaiting)
    {
        if (Find(disc) is not { } entry) return new(RipHistoryStatus.Rip);
        if (entry.Files is null)
            return entry.JobId is { } id && isWaiting(id) ? new(RipHistoryStatus.WaitingForReview, entry) : new(RipHistoryStatus.Rip, entry);
        if (entry.Files.Count == 0) return new(RipHistoryStatus.Rip, entry);

        var missing = entry.Files.Where(f => !File.Exists(f)).ToList();
        if (missing.Count == 0) return new(RipHistoryStatus.StillSaved, entry);
        // A NAS that isn't mounted looks like an empty (or missing) folder: that isn't the files being deleted.
        if (missing.Any(f => (entry.Roots ?? []).FirstOrDefault(r => IsUnder(f, r)) is { } root && !Reachable(root)))
            return new(RipHistoryStatus.LibraryUnreachable, entry, missing.Count);
        return new(RipHistoryStatus.Rip, entry, missing.Count);
    }

    private static bool IsUnder(string file, string root) =>
        Path.GetFullPath(file).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    private static bool Reachable(string root)
    {
        try { return Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Notes a disc that was read. Its files are added by <see cref="Saved"/> once they are saved.</summary>
    public void Add(DiscInfo disc, string? jobId = null) =>
        Change(() => _entries.Add(new Entry(Fingerprint(disc), disc.DisplayName, DateTimeOffset.Now, jobId)));

    /// <summary>The rip's files are saved: from now on the disc is skipped while they are all there.</summary>
    public void Saved(string jobId, IReadOnlyList<string> files, IReadOnlyList<string> roots) => Change(() =>
    {
        var i = _entries.FindLastIndex(e => e.JobId == jobId);
        if (i >= 0) _entries[i] = _entries[i] with { Files = files, Roots = roots };
    });

    /// <summary>The files a rip saved, as far as known.</summary>
    public IReadOnlyList<string> FilesOf(string jobId)
    {
        lock (_gate) return _entries.LastOrDefault(e => e.JobId == jobId)?.Files ?? [];
    }

    /// <summary>The rip was discarded: the disc is ripped again when it is next inserted.</summary>
    public void Forget(string jobId) => Change(() => _entries.RemoveAll(e => e.JobId == jobId));

    private void Change(Action change)
    {
        lock (_gate)
        {
            change();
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
