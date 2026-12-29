using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using VidF.Core;

namespace VidF.App;

static class Drawing
{
    public static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    public static IBrush Gap = null!, Panel = null!, Head = null!, Field = null!, Stage = null!, Line = null!, Ink = null!, Strong = null!, Dim = null!,
        Blue = null!, Red = null!, Flag = null!, Clip = null!, ClipHead = null!;

    /// <summary>Holt die Farben des Designs aus App.axaml, damit sie nur dort stehen.</summary>
    public static void LoadColors(ThemeVariant theme)
    {
        IBrush Get(string key) => Application.Current!.TryGetResource(key, theme, out var v) && v is ISolidColorBrush b
            ? new Avalonia.Media.Immutable.ImmutableSolidColorBrush(b.Color) : throw new KeyNotFoundException(key);
        Gap = Get(nameof(Gap)); Panel = Get(nameof(Panel)); Head = Get(nameof(Head)); Field = Get(nameof(Field)); Stage = Get(nameof(Stage));
        Line = Get(nameof(Line)); Ink = Get(nameof(Ink)); Strong = Get(nameof(Strong)); Dim = Get(nameof(Dim)); Blue = Get(nameof(Blue));
        Red = Get(nameof(Red)); Flag = Get(nameof(Flag)); Clip = Get(nameof(Clip)); ClipHead = Get(nameof(ClipHead));
    }

    static readonly Typeface Face = new("fonts:Inter#Inter");
    static readonly FontFeatureCollection Tabular = FontFeatureCollection.Parse("tnum");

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
