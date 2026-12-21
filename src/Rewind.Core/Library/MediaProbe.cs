using System.Globalization;
using System.Text.Json;
using Rewind.Core.Processes;

namespace Rewind.Core.Library;

/// <summary>What ffprobe says about a file: length, picture and the audio and subtitle languages.</summary>
public sealed record MediaDetails(
    TimeSpan Duration,
    string? VideoCodec,
    int? Width,
    int? Height,
    IReadOnlyList<string> Audio,
    IReadOnlyList<string> Subtitles,
    int Chapters)
{
    /// <summary>"1:52:10 · 1920×1080 h264 · audio eng, fra · subs eng".</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string> { Duration.ToString(Duration.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture) };
            if (Width is { } w && Height is { } h) parts.Add($"{w}×{h} {VideoCodec}".Trim());
            if (Audio.Count > 0) parts.Add("audio " + string.Join(", ", Audio));
            if (Subtitles.Count > 0) parts.Add("subs " + string.Join(", ", Subtitles));
            if (Chapters > 0) parts.Add($"{Chapters} chapters");
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>Reads files with <c>ffprobe -show_format -show_streams -show_chapters</c> (JSON output).</summary>
public sealed class MediaProbe(IProcessRunner runner, Func<string>? ffprobe = null)
{
    private readonly Func<string> _ffprobe = ffprobe ?? (() => "ffprobe");

    public bool IsAvailable => runner.Resolve(_ffprobe()) is not null;

    public async Task<MediaDetails?> ProbeAsync(string path, CancellationToken cancellationToken = default)
    {
        var exe = runner.Resolve(_ffprobe());
        if (exe is null) return null;
        var result = await runner.RunAsync(
            new ProcessSpec(exe, "-v", "quiet", "-print_format", "json", "-show_format", "-show_streams", "-show_chapters", path)
            {
                LowPriority = true,
            },
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return result.Succeeded ? Parse(string.Join('\n', result.StdOut)) : null;
    }

    internal static MediaDetails? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var duration = root.TryGetProperty("format", out var f) && f.TryGetProperty("duration", out var d)
                && double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var secs)
                ? TimeSpan.FromSeconds(secs) : TimeSpan.Zero;

            string? codec = null;
            int? width = null, height = null;
            var audio = new List<string>();
            var subs = new List<string>();
            if (root.TryGetProperty("streams", out var streams))
            {
                foreach (var s in streams.EnumerateArray())
                {
                    var type = s.TryGetProperty("codec_type", out var t) ? t.GetString() : null;
                    var lang = s.TryGetProperty("tags", out var tags) && tags.TryGetProperty("language", out var l) ? l.GetString() : null;
                    switch (type)
                    {
                        case "video" when width is null && !(s.TryGetProperty("disposition", out var disp) && disp.TryGetProperty("attached_pic", out var ap) && ap.GetInt32() == 1):
                            codec = s.TryGetProperty("codec_name", out var c) ? c.GetString() : null;
                            width = s.TryGetProperty("width", out var w) ? w.GetInt32() : null;
                            height = s.TryGetProperty("height", out var h) ? h.GetInt32() : null;
                            break;
                        case "audio":
                            audio.Add(lang ?? "und");
                            break;
                        case "subtitle":
                            subs.Add(lang ?? "und");
                            break;
                    }
                }
            }
            var chapters = root.TryGetProperty("chapters", out var ch) ? ch.GetArrayLength() : 0;
            return new MediaDetails(duration, codec, width, height, audio.Distinct().ToList(), subs.Distinct().ToList(), chapters);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}
