using System.Globalization;
using Rewind.Core.Discs;

namespace Rewind.Core.Ripping.MakeMkv;

/// <summary>A message makemkvcon printed (MSG lines), with its numeric code.</summary>
public sealed record MakeMkvMessage(int Code, string Text);

/// <summary>Builds a <see cref="DiscInfo"/> from the output of <c>makemkvcon -r info</c>.</summary>
public sealed class MakeMkvInfoParser
{
    private readonly Dictionary<int, string> _disc = new();
    private readonly SortedDictionary<int, Dictionary<int, string>> _titles = new();
    private readonly SortedDictionary<(int Title, int Stream), Dictionary<int, string>> _streams = new();
    private readonly List<MakeMkvMessage> _messages = new();

    public IReadOnlyList<MakeMkvMessage> Messages => _messages;

    public void Feed(string line)
    {
        var l = RobotLine.Parse(line);
        if (l is null) return;
        switch (l.Kind)
        {
            case "CINFO":
                _disc[l.Int(0)] = l.Field(2);
                break;
            case "TINFO":
                Get(_titles, l.Int(0))[l.Int(1)] = l.Field(3);
                break;
            case "SINFO":
                Get(_streams, (l.Int(0), l.Int(1)))[l.Int(2)] = l.Field(4);
                break;
            case "MSG":
                _messages.Add(new MakeMkvMessage(l.Int(0), l.Field(3)));
                break;
        }
    }

    public static DiscInfo Parse(IEnumerable<string> lines)
    {
        var p = new MakeMkvInfoParser();
        foreach (var line in lines) p.Feed(line);
        return p.Build();
    }

    public DiscInfo Build()
    {
        var type = _disc.GetValueOrDefault(MakeMkvAttribute.Type) switch
        {
            { } t when t.Contains("Blu-ray", StringComparison.OrdinalIgnoreCase) => DiscType.BluRay,
            { } t when t.Contains("DVD", StringComparison.OrdinalIgnoreCase) => DiscType.Dvd,
            _ => DiscType.Unknown,
        };

        var titles = _titles.Select(kv => BuildTitle(kv.Key, kv.Value)).ToList();
        return new DiscInfo(
            type,
            NullIfEmpty(_disc.GetValueOrDefault(MakeMkvAttribute.Name)),
            NullIfEmpty(_disc.GetValueOrDefault(MakeMkvAttribute.VolumeName)),
            titles);
    }

    private TitleInfo BuildTitle(int id, Dictionary<int, string> a)
    {
        var tracks = _streams
            .Where(kv => kv.Key.Title == id)
            .Select(kv => BuildTrack(kv.Key.Stream, kv.Value))
            .ToList();

        return new TitleInfo(
            id,
            NullIfEmpty(a.GetValueOrDefault(MakeMkvAttribute.Name)),
            ParseDuration(a.GetValueOrDefault(MakeMkvAttribute.Duration)),
            long.TryParse(a.GetValueOrDefault(MakeMkvAttribute.DiskSizeBytes), out var size) ? size : 0,
            int.TryParse(a.GetValueOrDefault(MakeMkvAttribute.ChapterCount), out var ch) ? ch : 0,
            NullIfEmpty(a.GetValueOrDefault(MakeMkvAttribute.SourceFileName)),
            NullIfEmpty(a.GetValueOrDefault(MakeMkvAttribute.OutputFileName)),
            tracks);
    }

    private static TrackInfo BuildTrack(int index, Dictionary<int, string> a)
    {
        var type = a.GetValueOrDefault(MakeMkvAttribute.Type) switch
        {
            "Video" => TrackType.Video,
            "Audio" => TrackType.Audio,
            "Subtitles" => TrackType.Subtitle,
            _ => TrackType.Unknown,
        };
        var flags = int.TryParse(a.GetValueOrDefault(MakeMkvAttribute.StreamFlags), out var f) ? (TrackFlags)f : TrackFlags.None;
        return new TrackInfo(
            index,
            type,
            NullIfEmpty(a.GetValueOrDefault(MakeMkvAttribute.LangCode)),
            NullIfEmpty(a.GetValueOrDefault(MakeMkvAttribute.LangName)),
            NullIfEmpty(a.GetValueOrDefault(MakeMkvAttribute.CodecShort)),
            NullIfEmpty(a.GetValueOrDefault(MakeMkvAttribute.CodecLong)),
            NullIfEmpty(a.GetValueOrDefault(MakeMkvAttribute.AudioChannelLayoutName)),
            NullIfEmpty(a.GetValueOrDefault(MakeMkvAttribute.VideoSize)),
            flags);
    }

    internal static TimeSpan ParseDuration(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return TimeSpan.Zero;
        var parts = s.Split(':');
        if (parts.Length == 3
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m)
            && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var sec))
            return new TimeSpan(h, m, sec);
        return TimeSpan.TryParse(s, CultureInfo.InvariantCulture, out var ts) ? ts : TimeSpan.Zero;
    }

    private static Dictionary<int, string> Get<TKey>(IDictionary<TKey, Dictionary<int, string>> d, TKey key)
    {
        if (!d.TryGetValue(key, out var v)) d[key] = v = new Dictionary<int, string>();
        return v;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
