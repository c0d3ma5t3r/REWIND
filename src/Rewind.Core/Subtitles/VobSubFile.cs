using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Rewind.Core.Subtitles;

/// <summary>
/// DVD picture subtitles as mkvextract writes them: an .idx text file with the palette and each subtitle's
/// time and place, and a .sub file with the pictures (run-length coded, four colors) in MPEG packets.
/// </summary>
public sealed partial class VobSubFile
{
    private readonly byte[] _sub;
    private readonly byte[] _luma = Enumerable.Range(0, 16).Select(i => (byte)(i * 17)).ToArray();

    public VobSubFile(string idx, byte[] sub)
    {
        _sub = sub;
        var entries = new List<(TimeSpan, long)>();
        foreach (var line in idx.Split('\n'))
        {
            if (line.StartsWith("palette:", StringComparison.OrdinalIgnoreCase))
            {
                var colors = line["palette:".Length..].Split(',', StringSplitOptions.TrimEntries);
                for (var i = 0; i < Math.Min(16, colors.Length); i++)
                    if (int.TryParse(colors[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
                        _luma[i] = (byte)((299 * (rgb >> 16 & 255) + 587 * (rgb >> 8 & 255) + 114 * (rgb & 255)) / 1000);
            }
            else if (Entry().Match(line) is { Success: true } m)
            {
                int N(int g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);
                entries.Add((new TimeSpan(0, N(1), N(2), N(3), N(4)), long.Parse(m.Groups[5].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
            }
        }
        Entries = entries;
    }

    /// <summary>Each subtitle's time and offset in the .sub file.</summary>
    public IReadOnlyList<(TimeSpan Start, long Offset)> Entries { get; }

    /// <summary>Decodes the subtitle at an offset; null when it is empty or damaged.</summary>
    public SubtitleBitmap? Decode(long offset)
    {
        try { return ReadPacket(offset) is { } spu ? DecodeSpu(spu) : null; }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>Joins the subtitle's data, which may be spread over several 2 KB MPEG packs.</summary>
    private byte[]? ReadPacket(long offset)
    {
        var at = checked((int)Math.Min(offset, int.MaxValue));
        var data = new List<byte>();
        var stream = -1;
        while (at + 6 <= _sub.Length)
        {
            if (_sub[at] != 0 || _sub[at + 1] != 0 || _sub[at + 2] != 1) return null;
            var id = _sub[at + 3];
            if (id == 0xBA)
            {
                at += 14 + (_sub[at + 13] & 7);
                continue;
            }
            var end = at + 6 + BinaryPrimitives.ReadUInt16BigEndian(_sub.AsSpan(at + 4));
            if (id == 0xBD)
            {
                var payload = at + 9 + _sub[at + 8];
                if (stream < 0) stream = _sub[payload];
                if (_sub[payload] == stream) data.AddRange(_sub.AsSpan(payload + 1, end - payload - 1));
                if (data.Count >= 2 && data.Count >= (data[0] << 8 | data[1])) return data.ToArray();
            }
            at = end;
        }
        return null;
    }

    private SubtitleBitmap? DecodeSpu(byte[] spu)
    {
        int U16(int i) => spu[i] << 8 | spu[i + 1];
        int[] colors = [0, 1, 2, 3], alphas = [0, 15, 15, 15];
        int x1 = 0, x2 = -1, y1 = 0, y2 = -1, top = 0, bottom = 0;

        // Control sequences: the first usually has everything; later ones hide or fade the subtitle.
        for (var seq = U16(2); ;)
        {
            var next = U16(seq + 2);
            var i = seq + 4;
            for (var done = false; !done && i < spu.Length;)
            {
                switch (spu[i++])
                {
                    case 0x03:
                        colors = Nibbles(spu, i);
                        i += 2;
                        break;
                    case 0x04:
                        // A fade starts and ends transparent: keep the most opaque.
                        if (Nibbles(spu, i) is var a && (seq == U16(2) || a.Sum() > alphas.Sum())) alphas = a;
                        i += 2;
                        break;
                    case 0x05:
                        x1 = spu[i] << 4 | spu[i + 1] >> 4;
                        x2 = (spu[i + 1] & 15) << 8 | spu[i + 2];
                        y1 = spu[i + 3] << 4 | spu[i + 4] >> 4;
                        y2 = (spu[i + 4] & 15) << 8 | spu[i + 5];
                        i += 6;
                        break;
                    case 0x06:
                        top = U16(i);
                        bottom = U16(i + 2);
                        i += 4;
                        break;
                    case 0x07:
                        i += U16(i);
                        break;
                    case 0x00 or 0x01 or 0x02:
                        break;
                    default:
                        done = true;
                        break;
                }
            }
            if (next <= seq) break;
            seq = next;
        }

        int width = x2 - x1 + 1, height = y2 - y1 + 1;
        if (width <= 0 || height <= 0 || top == 0) return null;
        var value = Enumerable.Range(0, 4).Select(c => (byte)(_luma[colors[c]] * alphas[c] / 15)).ToArray();
        // Dark text without an outline: its shape is in the opacity alone.
        if (value.Max() < 32) value = alphas.Select(a => (byte)(a * 17)).ToArray();

        var pixels = new byte[width * height];
        foreach (var (field, start) in new[] { (0, top), (1, bottom) })
        {
            var nibble = start * 2;
            int Next()
            {
                var b = spu[nibble / 2];
                return (nibble++ & 1) == 0 ? b >> 4 : b & 15;
            }
            for (var y = field; y < height; y += 2)
            {
                for (var x = 0; x < width;)
                {
                    var code = Next();
                    // Runs take 1 to 4 nibbles: each leading zero pair means one more.
                    for (var limit = 0x4; limit <= 0x40 && code < limit; limit <<= 2) code = code << 4 | Next();
                    var run = code >> 2;
                    if (run == 0 || run > width - x) run = width - x;
                    pixels.AsSpan(y * width + x, run).Fill(value[code & 3]);
                    x += run;
                }
                nibble = (nibble + 1) & ~1;
            }
        }
        return new SubtitleBitmap(width, height, pixels);
    }

    /// <summary>Four values in two bytes, stored for pixel values 3, 2, 1, 0.</summary>
    private static int[] Nibbles(byte[] b, int i) => [b[i + 1] & 15, b[i + 1] >> 4, b[i] & 15, b[i] >> 4];

    [GeneratedRegex(@"^timestamp:\s*(\d+):(\d+):(\d+):(\d+),\s*filepos:\s*([0-9a-fA-F]+)")]
    private static partial Regex Entry();
}
