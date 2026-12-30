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

/// <summary>One episode on a disc: "S01E01" and "Rose".</summary>
public sealed record ProgressEpisode(string Code, string? Name)
{
    /// <summary>The subtitles on the disc are this episode's.</summary>
    public bool Confirmed { get; init; }
}

/// <param name="Group">The box set: the disc label without its disc number ("DR_WHO_COMPLETE_SERIES_2018").</param>
/// <param name="Covers">What the disc holds: "S01E01–S01E05", or the movie's name.</param>
/// <param name="Episodes">Each episode on the disc, in order (empty for a movie or before the names are known).</param>
public sealed record DiscProgress(string JobId, string Group, string Disc, string Covers,
    DiscProgressState State, string? Detail, DateTimeOffset At, IReadOnlyList<ProgressEpisode>? Episodes = null)
{
    /// <summary>What the disc holds, from its episodes when they are known: entries kept from before may have the range wrong.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Holds => (Episodes ?? []).Select(e => DiscOrder.ParseCode(e.Code)).OfType<Metadata.EpisodeSlot>().ToList() is { Count: > 0 } slots
        ? Metadata.EpisodeSlot.RangeOf(slots) : Covers;
}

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
        RipJobState.Done => (DiscProgressState.Saved, RipQueue.DamageNote(job)),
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
        return Metadata.EpisodeSlot.RangeOf(codes.Select(DiscOrder.ParseCode).OfType<Metadata.EpisodeSlot>());
    }

    /// <summary>
    /// The box set a disc belongs to: its label without the disc number, so DR_WHO_COMPLETE_SERIES_2018_D1
    /// and _D2 go together ("_D2", "DISC 2", "DISC_02", "D2" at the end are dropped).
    /// </summary>
    public static string SetOf(string discName)
    {
        var set = DiscNumber().Replace(discName.Trim(), "").TrimEnd('_', '-', ' ', '.');
        return set.Length > 0 ? set : discName;
    }

    /// <summary>The disc's number in its box set: 5 for DR_WHO_COMPLETE_SERIES_2018_D5, null when the label has none.</summary>
    public static int? DiscNumberOf(string discName) =>
        DiscNumber().Match(discName.Trim()) is { Success: true, Index: > 0, Groups: var g } ? int.Parse(g[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;

    /// <summary>Each episode the job saves, with its code and title, in order.</summary>
    public static IReadOnlyList<ProgressEpisode> EpisodesOf(RipJob job) =>
        job.Titles.SelectMany(t => t.BaseTargets.Select(target => (t, target)))
            .Where(x => x.target.Length > 0)
            .Select(x => (Match: EpisodeCode().Match(Path.GetFileName(x.target)), x.t, x.target))
            .Where(x => x.Match.Success)
            .Select(x => new ProgressEpisode(x.Match.Value.ToUpperInvariant(), x.t.EpisodeNames?.GetValueOrDefault(x.target)))
            .ToList();

    /// <summary>Notes a job's disc, or its new state. Writes only when something shown changes.</summary>
    public void Update(RipJob job, string? covers = null, IReadOnlyList<ProgressEpisode>? suggested = null)
    {
        var (state, detail) = StateOf(job);
        lock (_gate)
        {
            var i = _discs.FindIndex(d => d.JobId == job.Id);
            var before = i >= 0 ? _discs[i] : null;
            // Before a held disc's names are approved, its suggestion; then what it is saved as.
            var episodes = EpisodesOf(job) is { Count: > 0 } named ? named : suggested ?? [];
            // The job's own names don't say what the subtitles confirmed: keep it for the same episodes.
            if (before?.Episodes is { } earlier && !ReferenceEquals(episodes, suggested))
                episodes = episodes.Select(e => earlier.Any(b => b.Confirmed && b.Code == e.Code) ? e with { Confirmed = true } : e).ToList();
            var entry = new DiscProgress(job.Id,
                SetOf(job.DiscName),
                job.DiscName,
                CoversOf(job) ?? covers ?? before?.Covers ?? "",
                state, detail, before?.At ?? DateTimeOffset.Now,
                episodes.Count > 0 ? episodes : before?.Episodes);
            if (before is not null && Same(before, entry)) return;
            if (i >= 0) _discs[i] = entry;
            else _discs.Add(entry);
            if (_discs.Count > Keep) _discs.RemoveRange(0, _discs.Count - Keep);
            Write();
        }
        Changed?.Invoke();
    }

    private static bool Same(DiscProgress a, DiscProgress b) =>
        a with { Episodes = null } == b with { Episodes = null }
        && (a.Episodes ?? []).SequenceEqual(b.Episodes ?? []);

    /// <summary>Only notes a job's new state if its disc is listed already.</summary>
    public void UpdateIfListed(RipJob job)
    {
        bool listed;
        lock (_gate) listed = _discs.Any(d => d.JobId == job.Id);
        if (listed) Update(job);
    }

    /// <summary>Forgets the discs of one group, or every disc, that are finished with.</summary>
    /// <param name="isLive">Whether a rip is still under way, waiting for review or can be resumed. When given, exactly
    /// the other discs go, also those of rips that were interrupted for good.</param>
    public void Clear(string? group = null, Func<string, bool>? isLive = null)
    {
        lock (_gate)
        {
            _discs.RemoveAll(d => (group is null || d.Group == group)
                && (isLive is not null ? !isLive(d.JobId)
                    : d.State is DiscProgressState.Saved or DiscProgressState.Failed or DiscProgressState.Cancelled));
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

    [GeneratedRegex(@"[ _.-]*(?:DISC|DISK|D)[ _.-]?0*(\d{1,2})$", RegexOptions.IgnoreCase)]
    private static partial Regex DiscNumber();

    [GeneratedRegex(@"S\d{2,}E\d{2,}(?:-E\d{2,})?", RegexOptions.IgnoreCase)]
    private static partial Regex EpisodeCode();
}
