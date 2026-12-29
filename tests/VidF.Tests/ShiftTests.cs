using VidF.Core;

namespace VidF.Tests;

/// <summary>Beim Durchschalten kommt erst ein kleines Bild, dann das volle. Beide müssen genau aufeinander liegen, sonst wackelt es.</summary>
public class ShiftTests
{
    [Theory, InlineData(898), InlineData(1101), InlineData(1438), InlineData(1530)]
    public void Reduced_preview_sits_exactly_on_the_full_image(int width)
    {
        var path = Clips.Temp($"ruhig{width}.mp4");
        Clips.Tools($"-f lavfi -i mandelbrot=s=1920x1080:r=30 -frames:v 2 -c:v libx264 -crf 12 -pix_fmt yuv420p \"{path}\"");
        using var d = VideoDecoder.Open(path);
        using var c = new Converter(d.Info);
        using var f = d.Get(0)!;
        var small = c.Convert(f, width, true);
        var full = Exporter.Resize(c.Convert(f), small.Width, small.Height);
        var (x, y) = Shift(full, small);
        Assert.True(Math.Abs(x) < 0.06 && Math.Abs(y) < 0.06, $"{width}: {x:0.000} {y:0.000} Pixel verschoben");
    }

    /// <summary>Verschiebung zwischen zwei fast gleichen Bildern in Bruchteilen eines Pixels (kleinste Quadrate).</summary>
    static (double, double) Shift(PixelImage a, PixelImage b)
    {
        double xx = 0, xy = 0, yy = 0, xt = 0, yt = 0;
        int V(PixelImage i, int x, int y) => i.Data[y * i.Stride + x * 4 + 1];
        for (int y = 2; y < a.Height - 2; y++)
            for (int x = 2; x < a.Width - 2; x++)
            {
                double gx = (V(a, x + 1, y) - V(a, x - 1, y)) / 2.0, gy = (V(a, x, y + 1) - V(a, x, y - 1)) / 2.0, t = V(a, x, y) - V(b, x, y);
                xx += gx * gx; xy += gx * gy; yy += gy * gy; xt += gx * t; yt += gy * t;
            }
        double det = xx * yy - xy * xy;
        return ((xt * yy - yt * xy) / det, (yt * xx - xt * xy) / det);
    }
}
