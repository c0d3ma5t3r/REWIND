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
        IReadOnlyList<PlannedTitle> Titles, Dictionary<int, string> Files, IReadOnlyList<string> Placed);

    public static void Save(RipJob job)
    {
        if (job.ResumeFolder is not { } dir) return;
        var manifest = new Manifest(job.Id, job.Device, job.DiscName, job.Root, job.DiscDoneAt, job.Automatic,
            job.Titles, job.HeldFiles.ToDictionary(), job.Placed);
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

    /// <summary>Unfinished jobs in one partial folder (such as <c>Shows/.rewind-partial</c>).</summary>
    public static IEnumerable<RipJob> Load(string partialFolder)
    {
        if (!Directory.Exists(partialFolder)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(partialFolder))
        {
            var path = Path.Combine(dir, FileName);
            if (!File.Exists(path)) continue;
            Manifest? m;
            try { m = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path), Json); }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { continue; }
            // A title whose read file is gone was finished; nothing to do if all are.
            if (m is null || !m.Titles.Any(t => m.Files.TryGetValue(t.Title.Id, out var f) && File.Exists(f))) continue;

            var job = new RipJob(m.Device, m.DiscName, m.Root, m.Titles)
            {
                Id = m.Id,
                Automatic = m.Automatic,
                HeldFiles = m.Files,
                ResumeFolder = dir,
                State = RipJobState.Writing,
                DiscDoneAt = m.DiscDoneAt,
                Step = "Carrying on after an interruption",
            };
            foreach (var placed in m.Placed) job.MarkPlaced(placed);
            job.CountEarlierEncodes();
            yield return job;
        }
    }
}
