using System.Globalization;
using System.Text.RegularExpressions;
using Rewind.Core.Discs;
using Rewind.Core.Processes;
using Rewind.Core.Ripping;

namespace Rewind.Core.Transcode;

/// <summary>What a rip saves: the lossless MKV, a smaller HEVC copy, or both.</summary>
public enum RipOutput
{
    Lossless,
    Smaller,
    Both,
}

/// <summary>
/// x265 constant quality (RF) per source. Lower is better quality and larger. HandBrake's own
/// 1080p presets use RF 22 at "medium"; "slow" with RF 21 (Blu-ray) and 20 (DVD, which has less detail
/// to lose) keeps them visually close to the disc at a fraction of the size.
/// </summary>
public sealed record EncodeSettings(int BlurayQuality = 21, int DvdQuality = 20, string Preset = "slow")
{
    public int QualityFor(DiscType type) => type == DiscType.Dvd ? DvdQuality : BlurayQuality;
}

/// <summary>Makes the smaller copy of one ripped MKV.</summary>
public interface IVideoEncoder
{
    Task EncodeAsync(string input, string output, DiscType source, IProgress<double>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// HEVC copies with HandBrakeCLI: 10-bit x265, constant quality, every audio and subtitle track and the
/// chapters kept. Dolby Digital, DTS, E-AC-3 and AAC audio are copied as they are; lossless tracks
/// (TrueHD, DTS-HD MA, LPCM), often 3–5 GB, become Opus, keeping their channel layout. DVDs, which are
/// often interlaced or telecined, are detelecined and deinterlaced where HandBrake finds combing.
/// </summary>
public sealed partial class HandBrakeEncoder(IProcessRunner runner, Func<EncodeSettings>? settings = null, Func<string>? handBrakeCli = null) : IVideoEncoder
{
    private readonly Func<EncodeSettings> _settings = settings ?? (() => new EncodeSettings());
    private readonly Func<string> _cli = handBrakeCli ?? (() => "HandBrakeCLI");

    public async Task EncodeAsync(string input, string output, DiscType source, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var exe = runner.Resolve(_cli()) ?? throw new RipFailedException(
            "HandBrakeCLI was not found, so the smaller copy can't be made. The AppImage includes it; otherwise install HandBrake's command-line tool.");
        var result = await runner.RunAsync(
            new ProcessSpec(exe, Arguments(input, output, source, _settings())) { LowPriority = true },
            onStdOut: line =>
            {
                if (ParseProgress(line) is { } p) progress?.Report(p);
            },
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded || !File.Exists(output) || new FileInfo(output).Length == 0)
        {
            var why = result.StdErr.LastOrDefault(l => l.Contains("rror", StringComparison.Ordinal)) ?? $"exit code {result.ExitCode}";
            throw new RipFailedException($"HandBrakeCLI could not make the smaller copy: {why}", result.StdErr.TakeLast(20).ToList());
        }
    }

    public static string[] Arguments(string input, string output, DiscType source, EncodeSettings settings)
    {
        var args = new List<string>
        {
            "--input", input, "--output", output, "--format", "av_mkv", "--markers",
            "--encoder", "x265_10bit", "--encoder-preset", settings.Preset,
            "--quality", settings.QualityFor(source).ToString(CultureInfo.InvariantCulture),
            // Keep the disc's frame rate (film stays 23.976, PAL 25).
            "--vfr",
            "--crop-mode", "conservative",
            "--all-audio", "--aencoder", "copy",
            "--audio-copy-mask", "ac3,eac3,dts,aac,mp3,opus,flac",
            "--audio-fallback", "opus", "--mixdown", "none",
            "--all-subtitles", "--subtitle-burned=none",
        };
        if (source == DiscType.Dvd)
        {
            // NTSC film DVDs are telecined; interlaced video DVDs are combed. Both are fixed only where found.
            args.AddRange(["--detelecine", "--comb-detect", "--decomb"]);
        }
        return [.. args];
    }

    /// <summary>"Encoding: task 1 of 1, 45.67 % (30.1 fps, …)" → 0.4567.</summary>
    public static double? ParseProgress(string line)
    {
        var m = ProgressLine().Match(line);
        return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct)
            ? Math.Clamp(pct / 100, 0, 1)
            : null;
    }

    [GeneratedRegex(@"Encoding: task \d+ of \d+, ([0-9.]+) %")]
    private static partial Regex ProgressLine();
}
