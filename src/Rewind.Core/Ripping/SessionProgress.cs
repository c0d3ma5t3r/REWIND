using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rewind.Core.Ripping;

/// <summary>Where one disc of a session is up to.</summary>
public enum DiscProgressState
{
    Reading,
    WaitingForReview,
    Saving,
    Encoding,
    Saved,
    Failed,
    Cancelled,
}

/// <param name="Group">The show's folder (such as "Doctor Who (2005)"), or "Movies".</param>
/// <param name="Covers">What the disc holds: "S01E01–S01E05", or the movie's name.</param>
public sealed record DiscProgress(string JobId, string Group, string Disc, string Covers,
    DiscProgressState State, string? Detail, DateTimeOffset At);

/// <summary>
/// Each disc of a long session (a box set, say) and where it is up to, grouped by show, so it's clear
/// where to carry on. Kept in ~/.local/state/rewind/progress.json, across restarts (newest 500 discs).
/// </summary>
public sealed partial class SessionProgress
{
    private const int Keep = 500;
    private readonly string _path;
    private readonly object _gate = new();
    private readonly List<DiscProgress> _discs;

    public SessionProgress(string path)
    {
        _path = path;
        try { _discs = File.Exists(path) ? JsonSerializer.Deserialize<List<DiscProgress>>(File.ReadAllText(path), Json) ?? [] : []; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { _discs = []; }
    }

    private static readonly JsonSerializerOptions Json = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public static SessionProgress Default() => new(Path.Combine(Settings.XdgPaths.StateHome, "rewind", "progress.json"));

    public event Action? Changed;

    /// <summary>Every disc, oldest first.</summary>
    public IReadOnlyList<DiscProgress> All
    {
        get { lock (_gate) return _discs.ToList(); }
    }

    /// <summary>The state a job's disc is in now.</summary>
    public static (DiscProgressState State, string? Detail) StateOf(RipJob job) => job.State switch
    {
        RipJobState.Queued or RipJobState.Ripping => (DiscProgressState.Reading, null),
        RipJobState.AwaitingReview => (DiscProgressState.WaitingForReview, job.Error),
        RipJobState.Writing when job.BackgroundStep?.Contains("smaller", StringComparison.OrdinalIgnoreCase) == true => (DiscProgressState.Encoding, null),
        RipJobState.Writing => (DiscProgressState.Saving, null),
        RipJobState.Done => (DiscProgressState.Saved, null),
        RipJobState.Failed => (DiscProgressState.Failed, job.Error),
        _ => (DiscProgressState.Cancelled, job.Step),
    };

    /// <summary>"S01E01–S01E05" from the titles' names, the movie's name, or null when there are no names yet.</summary>
    public static string? CoversOf(RipJob job)
    {
        var names = job.Titles.SelectMany(t => t.BaseTargets).Where(t => t.Length > 0).Select(Path.GetFileNameWithoutExtension).ToList();
        if (names.Count == 0) return null;
        var codes = names.Select(n => EpisodeCode().Match(n!)).Where(m => m.Success).Select(m => m.Value.ToUpperInvariant()).ToList();
        if (codes.Count == 0) return names.Count == 1 ? names[0] : $"{names[0]} and {names.Count - 1} more";
        return codes.Count == 1 ? codes[0] : $"{codes[0]}–{codes[^1]}";
    }

    /// <summary>The show's folder for an episode rip, else "Movies".</summary>
    public static string GroupOf(RipJob job)
    {
        var target = job.Titles.SelectMany(t => t.BaseTargets).FirstOrDefault(t => t.Length > 0);
        if (target is null || !EpisodeCode().IsMatch(Path.GetFileName(target))) return "Movies";
        var relative = Path.GetRelativePath(job.Root, target);
        var first = relative.Split(Path.DirectorySeparatorChar)[0];
        return first is ".." or "" ? "Shows" : first;
    }

    /// <summary>Notes a job's disc, or its new state. Writes only when something shown changes.</summary>
    public void Update(RipJob job, string? group = null, string? covers = null)
    {
        var (state, detail) = StateOf(job);
        lock (_gate)
        {
            var i = _discs.FindIndex(d => d.JobId == job.Id);
            var before = i >= 0 ? _discs[i] : null;
            // The group stays as first noted (auto-rip names it after the series), so a disc doesn't move once saved.
            var entry = new DiscProgress(job.Id,
                group ?? before?.Group ?? GroupOf(job),
                job.DiscName,
                CoversOf(job) ?? covers ?? before?.Covers ?? "",
                state, detail, before?.At ?? DateTimeOffset.Now);
            if (before is not null && before with { At = entry.At } == entry) return;
            if (i >= 0) _discs[i] = entry;
            else _discs.Add(entry);
            if (_discs.Count > Keep) _discs.RemoveRange(0, _discs.Count - Keep);
            Write();
        }
        Changed?.Invoke();
    }

    /// <summary>Only notes a job's new state if its disc is listed already.</summary>
    public void UpdateIfListed(RipJob job)
    {
        bool listed;
        lock (_gate) listed = _discs.Any(d => d.JobId == job.Id);
        if (listed) Update(job);
    }

    /// <summary>Forgets the discs of one group, or every disc that is finished with.</summary>
    public void Clear(string? group = null)
    {
        lock (_gate)
        {
            _discs.RemoveAll(d => (group is null || d.Group == group)
                && d.State is DiscProgressState.Saved or DiscProgressState.Failed or DiscProgressState.Cancelled);
            Write();
        }
        Changed?.Invoke();
    }

    private void Write()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_discs, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [GeneratedRegex(@"S\d{2,}E\d{2,}", RegexOptions.IgnoreCase)]
    private static partial Regex EpisodeCode();
}
