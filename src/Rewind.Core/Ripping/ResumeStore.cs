using System.Text.Json;

namespace Rewind.Core.Ripping;

/// <summary>
/// Saves a job whose disc has been read but whose files are still being split, encoded or copied
/// (<c>resume.json</c> beside the read files), so after a crash, a power cut or closing REWIND, the work
/// carries on from the first file not yet saved, without the disc.
/// </summary>
internal static class ResumeStore
{
    public const string FileName = "resume.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
    private static readonly object Gate = new();

    private sealed record Manifest(
        string Id, string Device, string DiscName, string Root, DateTimeOffset? DiscDoneAt, bool Automatic,
        IReadOnlyList<PlannedTitle> Titles, Dictionary<int, string> Files, IReadOnlyList<string> Placed,
        bool Stopped = false, string? ReviewData = null);

    public static void Save(RipJob job)
    {
        if (job.ResumeFolder is not { } dir) return;
        var manifest = new Manifest(job.Id, job.Device, job.DiscName, job.Root, job.DiscDoneAt, job.Automatic,
            job.Titles, job.HeldFiles.ToDictionary(), job.Placed, job.Stopped,
            job.HoldForReview ? job.ReviewData ?? "" : null);
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, FileName);
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(manifest, Json));
                File.Move(path + ".tmp", path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Takes the note away while the files stay, for a job that goes back to the review list.</summary>
    public static void Forget(RipJob job)
    {
        if (job.ResumeFolder is not { } dir) return;
        lock (Gate)
        {
            try { File.Delete(Path.Combine(dir, FileName)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Whether a folder holds a job to resume: its names are settled, so it isn't for the review list.</summary>
    public static bool IsIn(string dir) => Read(dir) is not null;

    private static Manifest? Read(string dir)
    {
        var path = Path.Combine(dir, FileName);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path), Json); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Unfinished jobs in one partial folder (such as <c>Shows/.rewind-partial</c>).</summary>
    public static IEnumerable<RipJob> Load(string partialFolder)
    {
        if (!Directory.Exists(partialFolder)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(partialFolder))
        {
            // A title whose read file is gone was finished; nothing to do if all are.
            if (Read(dir) is not { } m || !m.Titles.Any(t => m.Files.TryGetValue(t.Title.Id, out var f) && File.Exists(f))) continue;

            var job = new RipJob(m.Device, m.DiscName, m.Root, m.Titles)
            {
                Id = m.Id,
                Automatic = m.Automatic,
                HeldFiles = m.Files,
                ResumeFolder = dir,
                HoldForReview = m.ReviewData is not null,
                ReviewData = m.ReviewData is { Length: > 0 } notes ? notes : null,
                State = m.Stopped ? RipJobState.Cancelled : RipJobState.Writing,
                Stopped = m.Stopped,
                DiscDoneAt = m.DiscDoneAt,
                Step = m.Stopped ? "Stopped" : "Carrying on after an interruption",
            };
            foreach (var placed in m.Placed) job.MarkPlaced(placed);
            yield return job;
        }
    }
}
