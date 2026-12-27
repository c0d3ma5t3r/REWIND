using System.Text.Json;
using Rewind.Core.Discs;

namespace Rewind.Core.Ripping;

/// <summary>
/// Saves a held job beside its files (<c>review.json</c> in its partial folder), so discs read but not yet
/// approved are listed again after REWIND restarts.
/// </summary>
internal static class HeldJobStore
{
    public const string FileName = "review.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private sealed record Manifest(
        string Id, string Device, string DiscName, string Root, DateTimeOffset? DiscDoneAt,
        IReadOnlyList<TitleInfo> Titles, Dictionary<int, string> Files, string? ReviewData,
        IReadOnlyList<string>? Placed = null);

    public static void Save(RipJob job)
    {
        if (job.HeldFolder is not { } dir) return;
        var manifest = new Manifest(job.Id, job.Device, job.DiscName, job.Root, job.DiscDoneAt ?? DateTimeOffset.UtcNow,
            job.Titles.Select(t => t.Title).ToList(), job.HeldFiles.ToDictionary(), job.ReviewData, job.Placed);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, FileName);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(manifest, Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>Held jobs in one partial folder (such as <c>Shows/.rewind-partial</c>) that wait for their names.</summary>
    public static IEnumerable<RipJob> Load(string partialFolder)
    {
        if (!Directory.Exists(partialFolder)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(partialFolder))
        {
            var path = Path.Combine(dir, FileName);
            if (!File.Exists(path) || ResumeStore.IsIn(dir)) continue;
            Manifest? m;
            try { m = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path), Json); }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { continue; }
            if (m is null || !m.Files.Values.Any(File.Exists)) continue;
            // A read file goes once it is saved, so after an interrupted save some may be gone.
            if (m.Placed is not { Count: > 0 } && !m.Files.Values.All(File.Exists)) continue;

            var titles = m.Titles.Where(t => m.Files.ContainsKey(t.Id)).Select(t => new PlannedTitle(t, string.Empty)).ToList();
            var job = new RipJob(m.Device, m.DiscName, m.Root, titles)
            {
                Id = m.Id,
                HoldForReview = true,
                ReviewData = m.ReviewData,
                HeldFiles = m.Files,
                HeldFolder = dir,
                State = RipJobState.AwaitingReview,
                DiscDoneAt = m.DiscDoneAt,
                Step = "Waiting for you to check the names",
            };
            // Files saved before an interruption, when the names were approved: not made again.
            foreach (var placed in m.Placed ?? []) job.MarkPlaced(placed);
            yield return job;
        }
    }

    /// <summary>Writes the job's review notes again after they change (such as after renumbering).</summary>
    public static void Update(RipJob job)
    {
        if (job.State == RipJobState.AwaitingReview) Save(job);
    }
}
