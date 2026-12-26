using System.Globalization;
using System.Text.RegularExpressions;

namespace Rewind.Core.Subtitles;

/// <summary>One subtitle: when it appears, and what it says.</summary>
public sealed record SubtitleCue(TimeSpan Start, string Text);

/// <summary>Reads SubRip (.srt) text, which text subtitle tracks and OpenSubtitles downloads both use.</summary>
public static partial class SrtFile
{
    public static IReadOnlyList<SubtitleCue> Parse(string text)
    {
        var cues = new List<SubtitleCue>();
        TimeSpan? start = null;
        var lines = new List<string>();
        void Flush()
        {
            if (start is { } s && lines.Count > 0) cues.Add(new SubtitleCue(s, string.Join('\n', lines)));
            start = null;
            lines.Clear();
        }
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim('\r', ' ', '\t', '\uFEFF');
            if (Timing().Match(line) is { Success: true } m)
            {
                Flush();
                int N(int g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);
                start = new TimeSpan(0, N(1), N(2), N(3), N(4));
            }
            else if (line.Length == 0) Flush();
            else if (start is not null) lines.Add(line);
        }
        Flush();
        return cues;
    }

    [GeneratedRegex(@"^(\d{1,3}):(\d{2}):(\d{2})[,.](\d{3})\s*-->")]
    private static partial Regex Timing();
}
