using System.Globalization;
using Rewind.Core.Processes;

namespace Rewind.Core.Integrity;

/// <summary>Checks a video file for the damage that makes players skip, stutter or show blocks.</summary>
public interface IVideoChecker
{
    /// <param name="expected">The length the file should have (the disc title's, or the file it was made from); null when unknown.</param>
    Task<VideoCheck> CheckAsync(string path, TimeSpan? expected = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// Decodes every picture and sound frame with <c>ffprobe -show_entries frame=…</c>, which ships with
/// REWIND, and looks for three things: the video's timestamps jumping ahead (part of the video is
/// missing, so every player skips there), timestamps going backwards, and frames the decoder reports as
/// damaged. A DVD episode takes about half a minute, a Blu-ray film a few minutes, at low priority.
/// </summary>
public sealed class VideoChecker(IProcessRunner runner, Func<string>? ffprobe = null) : IVideoChecker
{
    private readonly Func<string> _ffprobe = ffprobe ?? (() => "ffprobe");

    public bool IsAvailable => runner.Resolve(_ffprobe()) is not null;

    public async Task<VideoCheck> CheckAsync(string path, TimeSpan? expected = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var exe = runner.Resolve(_ffprobe()) ?? throw new InvalidOperationException(
            "ffprobe was not found, so files can't be checked. The AppImage includes it; otherwise install ffmpeg.");

        var length = await DurationAsync(exe, path, cancellationToken).ConfigureAwait(false);
        var timeline = new FrameTimeline();
        var lastReport = DateTimeOffset.MinValue;
        var result = await runner.RunAsync(
            new ProcessSpec(exe, "-v", "error", "-show_entries", "frame=media_type,stream_index,pts_time", "-of", "compact", path)
            {
                LowPriority = true,
                // A Blu-ray film prints millions of frame lines; holding them all took gigabytes.
                KeepLastLines = 50,
            },
            onStdOut: line =>
            {
                timeline.Feed(line);
                if (progress is null || length is not { TotalSeconds: > 0 } total) return;
                if (DateTimeOffset.UtcNow - lastReport < TimeSpan.FromMilliseconds(500)) return;
                lastReport = DateTimeOffset.UtcNow;
                progress.Report(Math.Clamp(timeline.VideoEnd.TotalSeconds / total.TotalSeconds, 0, 1));
            },
            onStdErr: timeline.FeedError,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        progress?.Report(1);
        if (!result.Succeeded && timeline.Frames == 0)
        {
            var why = result.StdErr.LastOrDefault() ?? $"exit code {result.ExitCode}";
            return new VideoCheck(path, TimeSpan.Zero, [new VideoProblem(ProblemKind.Unreadable, "Can't be read: " + why)], DateTimeOffset.UtcNow);
        }
        return timeline.Result(path, length, expected);
    }

    private async Task<TimeSpan?> DurationAsync(string exe, string path, CancellationToken ct)
    {
        var result = await runner.RunAsync(
            new ProcessSpec(exe, "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", path),
            cancellationToken: ct).ConfigureAwait(false);
        return result.StdOut.Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) is { } text
               && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var secs)
            ? TimeSpan.FromSeconds(secs)
            : null;
    }
}

/// <summary>
/// Reads ffprobe's frame list (<c>-of compact</c>: "frame|media_type=video|stream_index=0|pts_time=12.345")
/// and its error lines, and works out where the video skips.
/// </summary>
public sealed class FrameTimeline
{
    /// <summary>A jump ahead longer than this is a skip. Pictures are 1/24 to 1/60 s apart, sound frames under 1/10 s.</summary>
    public static readonly TimeSpan SkipThreshold = TimeSpan.FromSeconds(1);

    /// <summary>Fewer decoder errors than this, with no skip, are usually one damaged frame at a cut: not worth a warning.</summary>
    public const int DamageThreshold = 10;

    /// <summary>Skips listed one by one; more are counted.</summary>
    private const int ListedSkips = 5;

    private double? _last;
    private int? _judge;
    private bool _judgingVideo;
    private readonly List<(double At, double Missing)> _skips = new();
    private readonly List<double> _backwards = new();
    private int _errors;

    public int Frames { get; private set; }
    public int Errors => _errors;
    public TimeSpan VideoEnd { get; private set; }

    public void Feed(string line)
    {
        if (!line.StartsWith("frame|", StringComparison.Ordinal)) return;
        string? type = null, index = null, pts = null;
        foreach (var part in line.AsSpan(6).ToString().Split('|'))
        {
            var eq = part.IndexOf('=');
            if (eq < 0) continue;
            var value = part[(eq + 1)..];
            switch (part[..eq])
            {
                case "media_type": type = value; break;
                case "stream_index": index = value; break;
                case "pts_time": pts = value; break;
            }
        }
        if (!int.TryParse(index, NumberStyles.Integer, CultureInfo.InvariantCulture, out var stream)) return;
        if (!double.TryParse(pts, NumberStyles.Float, CultureInfo.InvariantCulture, out var t)) return;
        Frames++;
        // One stream decides skips: the first video stream. Sound may pause where a disc has silence, and
        // subtitles are sparse anyway. Until a picture is seen (or in a file with none), the first sound stream.
        if (type == "video" && !_judgingVideo)
        {
            _judgingVideo = true;
            _judge = stream;
            _last = null;
        }
        else if (_judge is null && type == "audio") _judge = stream;
        if (stream != _judge) return;

        if (_last is { } previous)
        {
            var delta = t - previous;
            if (delta > SkipThreshold.TotalSeconds) _skips.Add((previous, delta));
            else if (delta < -0.5) _backwards.Add(previous);
        }
        _last = t;
        if (_judgingVideo && t > VideoEnd.TotalSeconds) VideoEnd = TimeSpan.FromSeconds(t);
    }

    /// <summary>Counts decoder and demuxer complaints, such as "[mpeg2video @ 0x…] ac-tex damaged at 33 26".</summary>
    public void FeedError(string line)
    {
        if (line.StartsWith('[') && line.Contains(" @ ", StringComparison.Ordinal)) Interlocked.Increment(ref _errors);
    }

    public VideoCheck Result(string path, TimeSpan? length, TimeSpan? expected)
    {
        var problems = new List<VideoProblem>();
        foreach (var (at, missing) in _skips.Take(ListedSkips))
        {
            var gap = TimeSpan.FromSeconds(missing);
            problems.Add(new VideoProblem(ProblemKind.Skip,
                $"Skips at {VideoCheck.Time(TimeSpan.FromSeconds(at))} ({Seconds(gap)} missing)", TimeSpan.FromSeconds(at), gap));
        }
        if (_skips.Count > ListedSkips)
            problems.Add(new VideoProblem(ProblemKind.Skip, $"{_skips.Count - ListedSkips} more skips"));
        if (_backwards.Count > 0)
            problems.Add(new VideoProblem(ProblemKind.Backwards,
                $"Jumps back at {VideoCheck.Time(TimeSpan.FromSeconds(_backwards[0]))}" + (_backwards.Count > 1 ? $" and {_backwards.Count - 1} more places" : ""),
                TimeSpan.FromSeconds(_backwards[0])));
        if (_errors >= DamageThreshold || (_errors > 0 && problems.Count > 0))
            problems.Add(new VideoProblem(ProblemKind.Damaged, _errors == 1 ? "1 damaged frame" : $"{_errors} damaged frames"));

        var duration = length ?? VideoEnd;
        if (expected is { } want && want > TimeSpan.Zero && duration > TimeSpan.Zero)
        {
            var allowed = TimeSpan.FromSeconds(Math.Max(2, want.TotalSeconds * 0.01));
            if (want - duration > allowed)
                problems.Add(new VideoProblem(ProblemKind.Shorter, $"{Seconds(want - duration)} shorter than it should be ({VideoCheck.Time(duration)} of {VideoCheck.Time(want)})"));
        }
        return new VideoCheck(path, duration, problems, DateTimeOffset.UtcNow);
    }

    private static string Seconds(TimeSpan t) =>
        t.TotalSeconds < 90 ? $"{t.TotalSeconds:0} s" : VideoCheck.Time(t);
}
