namespace Rewind.Core.Subtitles;

/// <summary>
/// Blu-ray picture subtitles (PGS, a .sup file): segments that define a palette, pictures and where they
/// are shown. Each subtitle is a composition segment, its palette and pictures, and an end segment.
/// </summary>
public static class PgsFile
{
    private sealed record Picture(int Width, int Height, List<byte> Data);

    private sealed record Placed(int Id, int X, int Y);

    /// <summary>The subtitles in order. Each is decoded only when asked for, as OCR needs just a sample.</summary>
    public static IReadOnlyList<(TimeSpan Start, Func<SubtitleBitmap?> Decode)> Parse(byte[] sup)
    {
        var result = new List<(TimeSpan, Func<SubtitleBitmap?>)>();
        var palettes = new Dictionary<int, byte[]>();
        var pictures = new Dictionary<int, Picture>();
        List<Placed> shown = [];
        int paletteId = 0, at = 0;
        var paletteOnly = false;
        var start = TimeSpan.Zero;

        while (at + 13 <= sup.Length && sup[at] == 'P' && sup[at + 1] == 'G')
        {
            var pts = (uint)(sup[at + 2] << 24 | sup[at + 3] << 16 | sup[at + 4] << 8 | sup[at + 5]);
            var type = sup[at + 10];
            var size = sup[at + 11] << 8 | sup[at + 12];
            at += 13;
            if (at + size > sup.Length) break;
            var s = sup.AsSpan(at, size);
            at += size;
            switch (type)
            {
                case 0x16 when size >= 11:
                    start = TimeSpan.FromSeconds(pts / 90000.0);
                    // An epoch start or acquisition point defines everything again.
                    if ((s[7] & 0xC0) != 0)
                    {
                        palettes = [];
                        pictures = [];
                    }
                    paletteOnly = (s[8] & 0x80) != 0;
                    paletteId = s[9];
                    shown = [];
                    for (int n = 0, i = 11; n < s[10] && i + 8 <= size; n++)
                    {
                        shown.Add(new Placed(s[i] << 8 | s[i + 1], s[i + 4] << 8 | s[i + 5], s[i + 6] << 8 | s[i + 7]));
                        i += (s[i + 3] & 0x80) != 0 ? 16 : 8;
                    }
                    break;
                case 0x14 when size >= 2:
                    // An update changes some entries of the palette; decoders already made keep their copy.
                    var palette = palettes.TryGetValue(s[0], out var old) ? (byte[])old.Clone() : new byte[256];
                    for (var i = 2; i + 5 <= size; i += 5)
                        palette[s[i]] = (byte)(Math.Clamp((s[i + 1] - 16) * 255 / 219, 0, 255) * s[i + 4] / 255);
                    palettes[s[0]] = palette;
                    break;
                case 0x15 when size >= 4:
                    var id = s[0] << 8 | s[1];
                    if ((s[3] & 0x80) != 0 && size >= 11)
                        pictures[id] = new Picture(s[7] << 8 | s[8], s[9] << 8 | s[10], [.. s[11..]]);
                    else if (pictures.TryGetValue(id, out var first))
                        first.Data.AddRange(s[4..]);
                    break;
                case 0x80 when shown.Count > 0 && !paletteOnly && palettes.ContainsKey(paletteId):
                    var colors = palettes[paletteId];
                    var parts = shown.Where(p => pictures.ContainsKey(p.Id)).Select(p => (p.X, p.Y, Picture: pictures[p.Id])).ToList();
                    if (parts.Count > 0) result.Add((start, () => Draw(parts, colors)));
                    break;
            }
        }
        return result;
    }

    private static SubtitleBitmap? Draw(List<(int X, int Y, Picture Picture)> parts, byte[] colors)
    {
        int left = parts.Min(p => p.X), top = parts.Min(p => p.Y);
        int width = parts.Max(p => p.X + p.Picture.Width) - left, height = parts.Max(p => p.Y + p.Picture.Height) - top;
        if (width is <= 0 or > 4096 || height is <= 0 or > 2304) return null;
        var pixels = new byte[width * height];
        foreach (var (px, py, picture) in parts)
        {
            var data = picture.Data;
            int x = 0, y = 0, i = 0;
            while (i < data.Count && y < picture.Height)
            {
                int color = data[i++], run = 1;
                if (color == 0)
                {
                    if (i >= data.Count) break;
                    var flags = data[i++];
                    run = flags & 0x3F;
                    if ((flags & 0x40) != 0)
                    {
                        if (i >= data.Count) break;
                        run = run << 8 | data[i++];
                    }
                    if ((flags & 0x80) != 0)
                    {
                        if (i >= data.Count) break;
                        color = data[i++];
                    }
                    if (run == 0)
                    {
                        x = 0;
                        y++;
                        continue;
                    }
                }
                run = Math.Min(run, picture.Width - x);
                if (run <= 0) continue;
                pixels.AsSpan((py - top + y) * width + px - left + x, run).Fill(colors[color]);
                x += run;
            }
        }
        return new SubtitleBitmap(width, height, pixels);
    }
}
