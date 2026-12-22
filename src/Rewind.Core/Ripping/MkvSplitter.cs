using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Rewind.Core.Processes;

namespace Rewind.Core.Ripping;

/// <summary>Splits one ripped MKV into several, at chapter marks, without re-encoding.</summary>
public interface IEpisodeSplitter
{
    /// <summary>Splits <paramref name="file"/> into <paramref name="parts"/> files in <paramref name="outputDir"/>, in order.</summary>
    Task<IReadOnlyList<string>> SplitAsync(string file, int parts, string outputDir, CancellationToken cancellationToken = default);
}

/// <summary>
/// Splits with MKVToolNix: <c>mkvextract … chapters --simple</c> reads the chapter times and
/// <c>mkvmerge --split chapters:…</c> cuts there. Each episode starts at the chapter mark nearest an
/// equal share of the running time, so a disc with 4 episodes of 6 chapters each splits at chapters
/// 7, 13 and 19. Cutting at chapters keeps every cut on a keyframe, so nothing is re-encoded.
/// </summary>
public sealed partial class MkvSplitter(IProcessRunner runner, Func<string>? mkvmerge = null, Func<string>? mkvextract = null) : IEpisodeSplitter
{
    private readonly Func<string> _mkvmerge = mkvmerge ?? (() => "mkvmerge");
    private readonly Func<string> _mkvextract = mkvextract ?? (() => "mkvextract");

    public async Task<IReadOnlyList<string>> SplitAsync(string file, int parts, string outputDir, CancellationToken cancellationToken = default)
    {
        var merge = runner.Resolve(_mkvmerge()) ?? throw new RipFailedException(
            "mkvmerge was not found, so the title can't be split into episodes. The AppImage includes it; otherwise install mkvtoolnix.");
        var extract = runner.Resolve(_mkvextract()) ?? throw new RipFailedException(
            "mkvextract was not found, so the title can't be split into episodes. The AppImage includes it; otherwise install mkvtoolnix.");

        var info = await runner.RunAsync(new ProcessSpec(merge, "-J", file), cancellationToken: cancellationToken).ConfigureAwait(false);
        var duration = ParseDuration(string.Join('\n', info.StdOut))
            ?? throw new RipFailedException($"mkvmerge could not read the length of {Path.GetFileName(file)}.");

        var chaptersFile = Path.Combine(outputDir, "chapters.txt");
        Directory.CreateDirectory(outputDir);
        var chapters = await runner.RunAsync(new ProcessSpec(extract, file, "chapters", "--simple", chaptersFile), cancellationToken: cancellationToken).ConfigureAwait(false);
        var starts = chapters.Succeeded && File.Exists(chaptersFile) ? ParseSimpleChapters(await File.ReadAllTextAsync(chaptersFile, cancellationToken).ConfigureAwait(false)) : [];
        File.Delete(chaptersFile);

        var splitAt = ChooseSplitChapters(starts, duration, parts)
            ?? throw new RipFailedException($"The title has {starts.Count} chapter(s), too few to split into {parts} episodes.");

        var pattern = Path.Combine(outputDir, "episode.mkv");
        var result = await runner.RunAsync(
            new ProcessSpec(merge, "-o", pattern, "--split", "chapters:" + string.Join(',', splitAt), file) { LowPriority = true },
            cancellationToken: cancellationToken).ConfigureAwait(false);
        // mkvmerge exits 1 for warnings, 2 for errors.
        if (result.ExitCode >= 2)
            throw new RipFailedException("mkvmerge could not split the title: " + string.Join(' ', result.StdOut.Concat(result.StdErr).Where(l => l.StartsWith("Error", StringComparison.Ordinal))));

        // mkvmerge numbers split files episode-001.mkv, episode-002.mkv, …
        var files = Directory.GetFiles(outputDir, "episode-*.mkv").Order(StringComparer.Ordinal).ToList();
        if (files.Count != parts)
            throw new RipFailedException($"Splitting made {files.Count} file(s) instead of {parts}.");
        return files;
    }

    /// <summary>
    /// The 1-based chapter numbers where episodes 2…n start, or null when there are too few chapters.
    /// Each is the chapter start nearest k/n of the running time, kept in order and never repeated.
    /// </summary>
    public static IReadOnlyList<int>? ChooseSplitChapters(IReadOnlyList<TimeSpan> starts, TimeSpan duration, int parts)
    {
        if (parts < 2 || starts.Count < parts) return null;
        var chosen = new List<int>();
        var previous = 0; // index of the chapter the current episode starts at
        for (var k = 1; k < parts; k++)
        {
            var target = duration.TotalSeconds * k / parts;
            // Leave enough chapters for the episodes still to come.
            var last = starts.Count - (parts - k);
            var best = -1;
            for (var i = previous + 1; i <= last; i++)
                if (best < 0 || Math.Abs(starts[i].TotalSeconds - target) < Math.Abs(starts[best].TotalSeconds - target))
                    best = i;
            if (best < 0) return null;
            chosen.Add(best + 1);
            previous = best;
        }
        return chosen;
    }

    /// <summary>OGM "simple" chapters: <c>CHAPTER01=00:00:00.000</c> lines.</summary>
    public static IReadOnlyList<TimeSpan> ParseSimpleChapters(string text) =>
        SimpleChapter().Matches(text)
            .Select(m => TimeSpan.ParseExact(m.Groups[1].Value, @"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture))
            .OrderBy(t => t)
            .ToList();

    /// <summary>The container duration from <c>mkvmerge -J</c>, in nanoseconds.</summary>
    public static TimeSpan? ParseDuration(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("container", out var c) && c.TryGetProperty("properties", out var p)
                   && p.TryGetProperty("duration", out var d) && d.TryGetInt64(out var ns)
                ? TimeSpan.FromTicks(ns / 100)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^CHAPTER\d+=(\d{2}:\d{2}:\d{2}\.\d{3})\s*$", RegexOptions.Multiline)]
    private static partial Regex SimpleChapter();
}
