using System.Globalization;
using System.Text.Json;
using Rewind.Core.Processes;
using Rewind.Core.Ripping;

namespace Rewind.Core.Subtitles;

/// <summary>What was said in each part of a ripped file, or why it can't be read.</summary>
public sealed record DiscDialogue(IReadOnlyList<IReadOnlyList<string>> Parts, string? Problem = null)
{
    public static DiscDialogue Failed(string problem) => new([], problem);
}

public interface IDiscSubtitleReader
{
    /// <summary>Reads a file's English subtitles, divided into <paramref name="parts"/> equal lengths of time.</summary>
    Task<DiscDialogue> ReadAsync(string file, int parts, CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads the English subtitles of a ripped MKV: <c>mkvextract</c> takes the tracks out, and picture
/// subtitles (DVD VobSub, Blu-ray PGS) are decoded here and read by Tesseract, a sample spread over the
/// episode. Text tracks, such as closed captions, need no text recognition.
/// </summary>
public sealed class DiscSubtitleReader(IProcessRunner runner) : IDiscSubtitleReader
{
    /// <summary>Picture subtitles read per episode: plenty to tell episodes apart, in well under a minute.</summary>
    private const int Sample = 120;

    /// <summary>A track with fewer subtitles only translates signs or foreign speech.</summary>
    private const int FewestCues = 40;

    internal sealed record Track(int Id, string Codec, bool English, bool Forced, string Name)
    {
        public bool IsText => Codec == "S_TEXT/UTF8";
        public bool IsVobSub => Codec == "S_VOBSUB";
        public string Extension => IsText ? "srt" : IsVobSub ? "sub" : "sup";
    }

    public async Task<DiscDialogue> ReadAsync(string file, int parts, CancellationToken cancellationToken = default)
    {
        if (runner.Resolve("mkvmerge") is not { } merge || runner.Resolve("mkvextract") is not { } extract)
            return DiscDialogue.Failed("mkvmerge and mkvextract were not found, so subtitles can't be read.");

        var info = await runner.RunAsync(new ProcessSpec(merge, "-J", file), cancellationToken: cancellationToken).ConfigureAwait(false);
        var json = string.Join('\n', info.StdOut);
        var tracks = ChooseTracks(ParseTracks(json));
        if (tracks.Count == 0) return DiscDialogue.Failed("This title has no English subtitles to check.");
        var duration = MkvSplitter.ParseDuration(json) ?? TimeSpan.Zero;

        var dir = Directory.CreateTempSubdirectory("rewind-subtitles-").FullName;
        try
        {
            // One pass over the file takes out every candidate track.
            var args = new List<string> { file, "tracks" };
            args.AddRange(tracks.Select(t => $"{t.Id}:{Path.Combine(dir, $"{t.Id}.{t.Extension}")}"));
            var result = await runner.RunAsync(new ProcessSpec(extract, args) { LowPriority = true }, cancellationToken: cancellationToken).ConfigureAwait(false);
            // mkvextract exits 1 for warnings, 2 for errors.
            if (result.ExitCode >= 2) return DiscDialogue.Failed("mkvextract could not read the subtitles.");

            var problem = "This title has too few English subtitles to check.";
            foreach (var track in tracks)
            {
                var path = Path.Combine(dir, $"{track.Id}.{track.Extension}");
                if (!File.Exists(path)) continue;
                List<IReadOnlyList<string>> dialogue;
                if (track.IsText)
                {
                    var cues = SrtFile.Parse(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
                    if (cues.Count < FewestCues) continue;
                    dialogue = Divide(cues, c => c.Start, duration, parts).Select(p => (IReadOnlyList<string>)p.Select(c => c.Text).ToList()).ToList();
                }
                else
                {
                    var pictures = await LoadPicturesAsync(track, path, cancellationToken).ConfigureAwait(false);
                    if (pictures.Count < FewestCues) continue;
                    if (runner.Resolve("tesseract") is not { } tesseract)
                        return DiscDialogue.Failed("Tesseract was not found, so picture subtitles can't be read. The AppImage includes it; otherwise install tesseract-ocr.");
                    dialogue = [];
                    foreach (var part in Divide(pictures, p => p.Start, duration, parts))
                        dialogue.Add(await RecognizeAsync(tesseract, Spread(part, Sample), track.IsVobSub ? 2 : 1, dir, cancellationToken).ConfigureAwait(false));
                }
                if (dialogue.Any(DialogueMatcher.IsEnglishDialogue)) return new DiscDialogue(dialogue);
                problem = "This title's English subtitles couldn't be read.";
            }
            return DiscDialogue.Failed(problem);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    internal static IReadOnlyList<Track> ParseTracks(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("tracks", out var tracks)) return [];
            var list = new List<Track>();
            foreach (var t in tracks.EnumerateArray())
            {
                if (t.GetProperty("type").GetString() != "subtitles") continue;
                var p = t.GetProperty("properties");
                string Text(string name) => p.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";
                list.Add(new Track(t.GetProperty("id").GetInt32(), Text("codec_id"),
                    Text("language") == "eng" || Text("language_ietf").StartsWith("en", StringComparison.Ordinal),
                    p.TryGetProperty("forced_track", out var f) && f.GetBoolean(), Text("track_name")));
            }
            return list;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>Up to three full English tracks to try, text first, commentary last.</summary>
    internal static IReadOnlyList<Track> ChooseTracks(IEnumerable<Track> tracks) => tracks
        .Where(t => t.English && !t.Forced && (t.IsText || t.IsVobSub || t.Codec == "S_HDMV/PGS"))
        .OrderBy(t => t.Name.Contains("comment", StringComparison.OrdinalIgnoreCase))
        .ThenBy(t => !t.IsText)
        .Take(3).ToList();

    /// <summary>
    /// The subtitles of each equal share of the running time. With several shares, those near a border are
    /// left out, as an episode may start a little before or after it.
    /// </summary>
    internal static IReadOnlyList<IReadOnlyList<T>> Divide<T>(IReadOnlyList<T> cues, Func<T, TimeSpan> start, TimeSpan duration, int parts)
    {
        if (parts <= 1) return [cues];
        var share = duration / parts;
        return Enumerable.Range(0, parts)
            .Select(k => (IReadOnlyList<T>)cues.Where(c => start(c) >= share * (k + 0.08) && start(c) <= share * (k + 0.92)).ToList())
            .ToList();
    }

    /// <summary>At most <paramref name="count"/> items, evenly spread.</summary>
    internal static IReadOnlyList<T> Spread<T>(IReadOnlyList<T> items, int count) =>
        items.Count <= count ? items : Enumerable.Range(0, count).Select(i => items[(int)((long)i * items.Count / count)]).ToList();

    private static async Task<IReadOnlyList<(TimeSpan Start, Func<SubtitleBitmap?> Decode)>> LoadPicturesAsync(Track track, string path, CancellationToken ct)
    {
        var data = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        if (!track.IsVobSub) return PgsFile.Parse(data);
        var idx = Path.ChangeExtension(path, ".idx");
        if (!File.Exists(idx)) return [];
        var vobsub = new VobSubFile(await File.ReadAllTextAsync(idx, ct).ConfigureAwait(false), data);
        return vobsub.Entries.Select(e => (e.Start, (Func<SubtitleBitmap?>)(() => vobsub.Decode(e.Offset)))).ToList();
    }

    /// <summary>Reads the pictures in one Tesseract run: a text file lists them, and the output has a page for each.</summary>
    private async Task<IReadOnlyList<string>> RecognizeAsync(string tesseract, IReadOnlyList<(TimeSpan Start, Func<SubtitleBitmap?> Decode)> pictures,
        int scale, string dir, CancellationToken ct)
    {
        var work = Directory.CreateDirectory(Path.Combine(dir, "ocr"));
        try
        {
            var files = new List<string>();
            foreach (var picture in pictures)
            {
                if (picture.Decode() is not { } bitmap) continue;
                var file = Path.Combine(work.FullName, string.Create(CultureInfo.InvariantCulture, $"{files.Count:0000}.pgm"));
                await File.WriteAllBytesAsync(file, bitmap.ToPgm(scale), ct).ConfigureAwait(false);
                files.Add(file);
            }
            if (files.Count == 0) return [];
            var list = Path.Combine(work.FullName, "list.txt");
            await File.WriteAllLinesAsync(list, files, ct).ConfigureAwait(false);
            var output = Path.Combine(work.FullName, "out");
            // --psm 6: one block of text. One thread: more gain nothing on pictures this small.
            var result = await runner.RunAsync(new ProcessSpec(tesseract, list, output, "-l", "eng", "--psm", "6", "--dpi", "150")
            {
                LowPriority = true,
                Environment = new Dictionary<string, string> { ["OMP_THREAD_LIMIT"] = "1" },
            }, cancellationToken: ct).ConfigureAwait(false);
            if (!result.Succeeded || !File.Exists(output + ".txt")) return [];
            return (await File.ReadAllTextAsync(output + ".txt", ct).ConfigureAwait(false)).Split('\f', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }
}
