using System.Text;

namespace Rewind.Core.Subtitles;

/// <summary>
/// A picture subtitle as brightness times opacity, 0 to 255 per pixel. Disc subtitles are light text with a
/// dark outline, so the text is bright here and the outline and background are dark.
/// </summary>
public sealed record SubtitleBitmap(int Width, int Height, byte[] Pixels)
{
    private const int Margin = 16;

    /// <summary>
    /// The picture as Tesseract reads best: dark text on white with a margin, contrast stretched (some discs
    /// use gray or colored text), enlarged <paramref name="scale"/> times, as a binary PGM file.
    /// </summary>
    public byte[] ToPgm(int scale)
    {
        int max = Pixels.Length == 0 ? 0 : Pixels.Max();
        int w = Width * scale + 2 * Margin, h = Height * scale + 2 * Margin;
        var header = Encoding.ASCII.GetBytes($"P5\n{w} {h}\n255\n");
        var file = new byte[header.Length + w * h];
        header.CopyTo(file, 0);
        Array.Fill(file, (byte)255, header.Length, w * h);
        if (max == 0) return file;
        for (var y = 0; y < Height * scale; y++)
        {
            var (y0, y1, fy) = Between(y, scale, Height);
            var row = header.Length + (y + Margin) * w + Margin;
            for (var x = 0; x < Width * scale; x++)
            {
                var (x0, x1, fx) = Between(x, scale, Width);
                var top = Pixels[y0 * Width + x0] * (1 - fx) + Pixels[y0 * Width + x1] * fx;
                var bottom = Pixels[y1 * Width + x0] * (1 - fx) + Pixels[y1 * Width + x1] * fx;
                file[row + x] = (byte)(255 - Math.Min(255, (top * (1 - fy) + bottom * fy) * 255 / max));
            }
        }
        return file;
    }

    private static (int, int, double) Between(int pixel, int scale, int size)
    {
        var at = Math.Clamp((pixel + 0.5) / scale - 0.5, 0, size - 1);
        var low = (int)at;
        return (low, Math.Min(low + 1, size - 1), at - low);
    }
}
