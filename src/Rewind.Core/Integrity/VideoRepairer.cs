using Rewind.Core.Discs;
using Rewind.Core.Transcode;

namespace Rewind.Core.Integrity;

/// <summary>What a repair did.</summary>
/// <param name="Path">The repaired file, under the original's name.</param>
/// <param name="OriginalKeptAt">Where the damaged original was moved to.</param>
/// <param name="Check">The check of the repaired file.</param>
public sealed record RepairResult(string Path, string OriginalKeptAt, VideoCheck Check);

/// <summary>
/// Repairs a damaged library file by re-encoding it with HandBrake at a constant frame rate (see
/// <see cref="HandBrakeEncoder.RepairAsync"/>), so it plays through without skipping. The repaired file
/// takes the original's name; the original is moved to a hidden ".rewind-originals" folder in the
/// library, which Jellyfin and Plex skip, until you delete it. A lossless file becomes HEVC: the only way
/// to get the lost part back is to read the disc again.
/// </summary>
public sealed class VideoRepairer(HandBrakeEncoder encoder, IVideoChecker checker, VideoCheckStore? store = null)
{
    public const string OriginalsFolderName = ".rewind-originals";

    /// <param name="source">DVD gets HandBrake's deinterlacing, as when the smaller copies are made.</param>
    public async Task<RepairResult> RepairAsync(string path, string libraryRoot, DiscType source, IProgress<(string Step, double Fraction)>? progress = null, CancellationToken cancellationToken = default)
    {
        var folder = System.IO.Path.GetDirectoryName(path)!;
        var temp = System.IO.Path.Combine(libraryRoot, Ripping.RipQueue.PartialFolderName, "repair", Guid.NewGuid().ToString("N")[..8] + ".mkv");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(temp)!);
        try
        {
            await encoder.RepairAsync(path, temp, source,
                new Progress(f => progress?.Report(("Making a clean copy", f * 0.9))), cancellationToken).ConfigureAwait(false);

            progress?.Report(("Checking the clean copy", 0.9));
            var check = await checker.CheckAsync(temp, null,
                new Progress(f => progress?.Report(("Checking the clean copy", 0.9 + f * 0.1))), cancellationToken).ConfigureAwait(false);

            var kept = KeepOriginal(path, libraryRoot);
            File.Move(temp, path);
            var result = new RepairResult(path, kept, check with { Path = path });
            store?.Save(result.Check);
            return result;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (IOException) { }
        }
    }

    /// <summary>Moves the original into the hidden originals folder, keeping its place under the library root.</summary>
    internal static string KeepOriginal(string path, string libraryRoot)
    {
        var originals = System.IO.Path.Combine(libraryRoot, OriginalsFolderName);
        Directory.CreateDirectory(originals);
        // Jellyfin skips a folder holding .ignore, Plex one whose .plexignore matches everything.
        foreach (var marker in new[] { ".ignore", ".plexignore" })
        {
            var file = System.IO.Path.Combine(originals, marker);
            if (!File.Exists(file)) File.WriteAllText(file, marker == ".plexignore" ? "*\n" : "");
        }

        var relative = System.IO.Path.GetRelativePath(libraryRoot, path);
        if (relative.StartsWith("..", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(relative))
            relative = System.IO.Path.GetFileName(path);
        var target = System.IO.Path.Combine(originals, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
        var stem = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(target)!, System.IO.Path.GetFileNameWithoutExtension(target));
        var ext = System.IO.Path.GetExtension(target);
        for (var n = 2; File.Exists(target); n++) target = $"{stem} ({n}){ext}";
        File.Move(path, target);
        return target;
    }

    private sealed class Progress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
