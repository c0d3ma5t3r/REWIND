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

    public Task EncodeAsync(string input, string output, DiscType source, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        RunAsync(Arguments(input, output, source, _settings()), output, progress, cancellationToken);

    /// <summary>
    /// Makes a clean copy of a damaged file: the same encode, but at a constant frame rate, so HandBrake
    /// closes each gap in the timestamps instead of carrying it over. The copy plays straight through;
    /// what was missing stays missing, and damaged pictures are smoothed over by the decoder.
    /// </summary>
    public Task RepairAsync(string input, string output, DiscType source, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        RunAsync(Arguments(input, output, source, _settings(), closeGaps: true), output, progress, cancellationToken);

    private async Task RunAsync(string[] arguments, string output, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var exe = runner.Resolve(_cli()) ?? throw new RipFailedException(
            "HandBrakeCLI was not found, so the smaller copy can't be made. The AppImage includes it; otherwise install HandBrake's command-line tool.");
        var result = await runner.RunAsync(
            new ProcessSpec(exe, arguments) { LowPriority = true },
            onStdOut: line =>
            {
                if (ParseProgress(line) is { } p) progress?.Report(p);
            },
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded || !File.Exists(output) || new FileInfo(output).Length == 0)
        {
            var why = result.StdErr.LastOrDefault(l => l.Contains("rror", StringComparison.Ordinal)) ?? $"exit code {result.ExitCode}";
            throw new RipFailedException($"HandBrakeCLI stopped: {why}", result.StdErr.TakeLast(20).ToList());
        }
    }

    /// <param name="closeGaps">Constant frame rate instead of the disc's own timing, for <see cref="RepairAsync"/>.</param>
    public static string[] Arguments(string input, string output, DiscType source, EncodeSettings settings, bool closeGaps = false)
    {
        var args = new List<string>
        {
            "--input", input, "--output", output, "--format", "av_mkv", "--markers",
            "--encoder", "x265_10bit", "--encoder-preset", settings.Preset,
            "--quality", settings.QualityFor(source).ToString(CultureInfo.InvariantCulture),
            // Keep the disc's frame rate (film stays 23.976, PAL 25). --cfr keeps the source's rate too, but
            // gives every frame its slot, so a jump in the timestamps is closed up rather than copied.
            closeGaps ? "--cfr" : "--vfr",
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
