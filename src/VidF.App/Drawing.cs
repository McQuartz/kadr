using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using VidF.Core;

namespace VidF.App;

static class Drawing
{
    public static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    public static readonly IBrush Gap = Brush(0x0e0e0f), Panel = Brush(0x1f1f20), Head = Brush(0x272728), Field = Brush(0x141415),
        Line = Brush(0x343436), Ink = Brush(0xd2d2d3), Dim = Brush(0x9a9a9c), Blue = Brush(0x5aa7f0), Red = Brush(0xe8493f), Flag = Brush(0xd9b23c),
        Clip = Brush(0x3a4a5c), ClipHead = Brush(0x4a5f77);
    static readonly Typeface Face = new("fonts:Inter#Inter");
    static readonly FontFeatureCollection Tabular = FontFeatureCollection.Parse("tnum");

    static IBrush Brush(uint rgb) => new Avalonia.Media.Immutable.ImmutableSolidColorBrush(0xff000000 | rgb);
    public static IPen Pen(IBrush b, double w = 1) => new Avalonia.Media.Immutable.ImmutablePen((Avalonia.Media.Immutable.ImmutableSolidColorBrush)b, w);

    public static FormattedText Text(string s, double size, IBrush brush)
    {
        var t = new FormattedText(s, De, FlowDirection.LeftToRight, Face, size, brush);
        t.SetFontFeatures(Tabular);
        return t;
    }

    public static string Number(int frame) => (frame + 1).ToString("N0", De);

    /// <summary>Darf auf jedem Thread laufen.</summary>
    public static Bitmap ToBitmap(PixelImage img)
    {
        var h = GCHandle.Alloc(img.Data, GCHandleType.Pinned);
        try { return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, h.AddrOfPinnedObject(), new PixelSize(img.Width, img.Height), new Vector(96, 96), img.Stride); }
        finally { h.Free(); }
    }

    /// <summary>Zeichnet das Bild formatfüllend in das Feld, Überstand wird abgeschnitten.</summary>
    public static void Cover(DrawingContext g, Bitmap b, Rect box)
    {
        double w = b.PixelSize.Width, h = b.PixelSize.Height, s = Math.Max(box.Width / w, box.Height / h);
        var src = new Rect((w - box.Width / s) / 2, (h - box.Height / s) / 2, box.Width / s, box.Height / s);
        g.DrawImage(b, src, box);
    }

    public static void Contain(DrawingContext g, Bitmap b, Rect box)
    {
        double w = b.PixelSize.Width, h = b.PixelSize.Height, s = Math.Min(box.Width / w, box.Height / h);
        g.DrawImage(b, new Rect(0, 0, w, h), new Rect(box.X + (box.Width - w * s) / 2, box.Y + (box.Height - h * s) / 2, w * s, h * s));
    }
}

/// <summary>Hält die Grafikobjekte zu den Vorschaubildern des aktiven Videos.</summary>
sealed class ThumbImages
{
    const int Max = 700;
    readonly Dictionary<int, LinkedListNode<(int Frame, Bitmap Image)>> _map = [];
    readonly LinkedList<(int Frame, Bitmap Image)> _lru = [];

    public Bitmap? Get(ThumbServer? server, int frame)
    {
        if (_map.TryGetValue(frame, out var node))
        {
            _lru.Remove(node); _lru.AddFirst(node);
            return node.Value.Image;
        }
        if (server?.TryGet(frame) is not { } px) return null;
        var bmp = Drawing.ToBitmap(px);
        _map[frame] = _lru.AddFirst((frame, bmp));
        // Freigabe übernimmt die Speicherbereinigung: Das Bild könnte noch im laufenden Zeichenvorgang stecken.
        if (_lru.Count > Max) { _map.Remove(_lru.Last!.Value.Frame); _lru.RemoveLast(); }
        return bmp;
    }

    /// <summary>Das vorhandene Bild, das frame am nächsten liegt.</summary>
    public (int Frame, Bitmap Image)? Nearest(int frame)
    {
        (int, Bitmap)? best = null; long d = long.MaxValue;
        foreach (var x in _lru) if (Math.Abs((long)x.Frame - frame) < d) { d = Math.Abs((long)x.Frame - frame); best = x; }
        return best;
    }

    public void Clear() { _map.Clear(); _lru.Clear(); }
}
