using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using VidF.Core;

namespace VidF.App;

public enum CompareMode { Off, SideBySide, Wipe, Difference }

/// <summary>Große Vorschau mit Zoom bis auf den Pixel, Vergleich und Zuschnitt.</summary>
public sealed class Viewer : Control
{
    Bitmap? _image, _pinned, _difference;
    Size _full;
    double _zoom;          // 0 heißt einpassen, sonst Bildschirmpixel pro Bildpixel
    Point _center;         // Bildpunkt in der Mitte
    double _wipe = 0.5;
    Point _last;
    string _drag = "";
    CropRect _dragCrop;
    Point _dragStart;

    public event Action? ZoomChanged;
    public event Action<CropRect>? CropChanged;

    public CompareMode Mode { get; set { field = value; InvalidateVisual(); } }
    public CropRect? Crop { get; set { field = value; InvalidateVisual(); } }
    /// <summary>Seitenverhältnis beim Zuschneiden, 0 heißt frei.</summary>
    public double CropAspect { get; set; }

    public Viewer() { ClipToBounds = true; Focusable = true; }

    public Size FullSize { get => _full; set { _full = value; if (_zoom == 0) Center(); InvalidateVisual(); } }

    Bitmap? _stand;

    public void Show(Bitmap? image) { _stand = null; Swap(ref _image, image); }

    /// <summary>Zeigt ein kleines Vorschaubild als Platzhalter, bis das echte Bild kommt. Gehört weiter dem Aufrufer.</summary>
    public void ShowStandIn(Bitmap image) { _stand = image; StandIns++; InvalidateVisual(); }
    public void HideStandIn() { if (_stand != null) { _stand = null; InvalidateVisual(); } }
    /// <summary>Für den Selbsttest.</summary>
    internal int StandIns { get; private set; }

    public void ShowPinned(Bitmap? image) => Swap(ref _pinned, image);
    public void ShowDifference(Bitmap? image) => Swap(ref _difference, image);

    void Swap(ref Bitmap? slot, Bitmap? image)
    {
        var old = slot;
        slot = image;
        InvalidateVisual();
        // Erst freigeben, wenn sicher neu gezeichnet wurde. Sonst sammeln sich bei 4K schnell Gigabytes an.
        if (old != null) Avalonia.Threading.DispatcherTimer.RunOnce(old.Dispose, TimeSpan.FromMilliseconds(250));
    }

    void Center() => _center = new Point(_full.Width / 2, _full.Height / 2);

    double Scaling => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    Rect Pane => Mode == CompareMode.SideBySide ? new Rect(0, 0, Math.Max(1, (Bounds.Width - 4) / 2), Bounds.Height) : new Rect(Bounds.Size);

    double Fit
    {
        get
        {
            var p = Pane;
            return _full.Width <= 0 ? 1 : Math.Max(0.001, Math.Min((p.Width - 16) / _full.Width, (p.Height - 16) / _full.Height));
        }
    }

    double Scale => _zoom == 0 ? Fit : _zoom / Scaling;
    public double ZoomPercent => Scale * Scaling * 100;
    public bool IsFit => _zoom == 0;

    /// <summary>So viele echte Pixel ist das ganze Bild auf dem Schirm breit.</summary>
    public int NeededWidth => _full.Width <= 0 ? 0 : (int)Math.Ceiling(Scale * Scaling * _full.Width);

    public void SetZoom(double zoom, Point? at = null)
    {
        double before = Scale;
        var p = at ?? Pane.Center;
        if (Mode == CompareMode.SideBySide && p.X > Pane.Width) p -= new Vector(Pane.Width + 4, 0);
        var fixedPoint = _center + (p - Pane.Center) / before;
        _zoom = zoom <= 0 ? 0 : Math.Clamp(zoom, 0.02, 64);
        if (_zoom == 0) Center();
        else { _center = fixedPoint - (p - Pane.Center) / Scale; Limit(); }
        InvalidateVisual();
        ZoomChanged?.Invoke();
    }

    public void ZoomBy(double factor, Point? at = null)
    {
        double now = Scale * Scaling, next = now * factor;
        // Bei 100 % kurz einrasten, da ist ein Bildpixel genau ein Bildschirmpixel.
        if ((now < 1 && next > 1) || (now > 1 && next < 1)) next = 1;
        SetZoom(next <= Fit * Scaling * 1.001 && factor < 1 ? 0 : next, at);
    }

    void Limit() => _center = new Point(Math.Clamp(_center.X, 0, _full.Width), Math.Clamp(_center.Y, 0, _full.Height));

    Rect ImageRect(Rect pane) => new(pane.Center.X - _center.X * Scale, pane.Center.Y - _center.Y * Scale, _full.Width * Scale, _full.Height * Scale);

    public override void Render(DrawingContext g)
    {
        g.FillRectangle(Drawing.Stage, new Rect(Bounds.Size));
        if (_full.Width <= 0) return;
        double px = Scale * Scaling;
        using var _ = g.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = px >= 2 ? BitmapInterpolationMode.None : BitmapInterpolationMode.MediumQuality });
        var pane = Pane;
        var r = ImageRect(pane);
        switch (Mode)
        {
            case CompareMode.SideBySide:
                var right = pane.Translate(new Vector(pane.Width + 4, 0));
                using (g.PushClip(pane)) Draw(g, _pinned, r);
                using (g.PushClip(right)) Draw(g, _image, r.Translate(new Vector(pane.Width + 4, 0)));
                g.FillRectangle(Drawing.Gap, new Rect(pane.Width, 0, 4, Bounds.Height));
                Letter(g, "A", pane.X + 8); Letter(g, "B", right.X + 8);
                break;
            case CompareMode.Wipe:
                double x = Math.Clamp(r.X + r.Width * _wipe, 0, Bounds.Width);
                using (g.PushClip(new Rect(0, 0, x, Bounds.Height))) Draw(g, _pinned, r);
                using (g.PushClip(new Rect(x, 0, Math.Max(0, Bounds.Width - x), Bounds.Height))) Draw(g, _image, r);
                g.FillRectangle(Brushes.White, new Rect(x - 0.5, 0, 1, Bounds.Height));
                g.DrawRectangle(Drawing.Head, Drawing.Pen(Drawing.Ink), new Rect(x - 5, Bounds.Height / 2 - 14, 10, 28), 2, 2);
                Letter(g, "A", 8); Letter(g, "B", Bounds.Width - 26);
                break;
            case CompareMode.Difference:
                Draw(g, _difference, r);
                break;
            default:
                Draw(g, _stand ?? _image, r);
                if (px >= 12) Grid(g, r);
                if (Crop is { } c) DrawCrop(g, c, r);
                break;
        }
    }

    static void Draw(DrawingContext g, Bitmap? b, Rect r)
    {
        if (b != null) g.DrawImage(b, new Rect(0, 0, b.PixelSize.Width, b.PixelSize.Height), r);
    }

    static void Letter(DrawingContext g, string s, double x)
    {
        g.FillRectangle(Drawing.Head, new Rect(x, 8, 18, 18));
        var t = Drawing.Text(s, 11, Drawing.Ink);
        g.DrawText(t, new Point(x + 9 - t.Width / 2, 17 - t.Height / 2));
    }

    void Grid(DrawingContext g, Rect r)
    {
        var pen = new Pen(new SolidColorBrush(Colors.Black, 0.25));
        for (double x = r.X + Math.Max(0, Math.Floor(-r.X / Scale)) * Scale; x < Math.Min(r.Right, Bounds.Width); x += Scale)
            g.DrawLine(pen, new(x, Math.Max(0, r.Y)), new(x, Math.Min(Bounds.Height, r.Bottom)));
        for (double y = r.Y + Math.Max(0, Math.Floor(-r.Y / Scale)) * Scale; y < Math.Min(r.Bottom, Bounds.Height); y += Scale)
            g.DrawLine(pen, new(Math.Max(0, r.X), y), new(Math.Min(Bounds.Width, r.Right), y));
    }

    Rect ToScreen(CropRect c, Rect r) => new(r.X + c.X * Scale, r.Y + c.Y * Scale, c.Width * Scale, c.Height * Scale);

    void DrawCrop(DrawingContext g, CropRect c, Rect r)
    {
        var k = ToScreen(c, r);
        var shade = new SolidColorBrush(Colors.Black, 0.6);
        g.FillRectangle(shade, new Rect(r.X, r.Y, r.Width, Math.Max(0, k.Y - r.Y)));
        g.FillRectangle(shade, new Rect(r.X, k.Bottom, r.Width, Math.Max(0, r.Bottom - k.Bottom)));
        g.FillRectangle(shade, new Rect(r.X, k.Y, Math.Max(0, k.X - r.X), k.Height));
        g.FillRectangle(shade, new Rect(k.Right, k.Y, Math.Max(0, r.Right - k.Right), k.Height));
        g.DrawRectangle(null, new Pen(Brushes.White), k);
        var thin = new Pen(new SolidColorBrush(Colors.White, 0.35));
        for (int i = 1; i < 3; i++)
        {
            g.DrawLine(thin, new(k.X + k.Width * i / 3, k.Y), new(k.X + k.Width * i / 3, k.Bottom));
            g.DrawLine(thin, new(k.X, k.Y + k.Height * i / 3), new(k.Right, k.Y + k.Height * i / 3));
        }
        foreach (var (_, p) in Handles(k)) g.FillRectangle(Brushes.White, new Rect(p.X - 4, p.Y - 4, 8, 8));
    }

    static IEnumerable<(string, Point)> Handles(Rect k) =>
    [
        ("NW", k.TopLeft), ("NE", k.TopRight), ("SW", k.BottomLeft), ("SE", k.BottomRight),
        ("N", new(k.Center.X, k.Y)), ("S", new(k.Center.X, k.Bottom)), ("W", new(k.X, k.Center.Y)), ("E", new(k.Right, k.Center.Y)),
    ];

    string Hit(Point p)
    {
        if (Mode == CompareMode.Wipe)
        {
            var r = ImageRect(Pane);
            if (Math.Abs(p.X - (r.X + r.Width * _wipe)) < 10) return "wipe";
        }
        if (Mode == CompareMode.Off && Crop is { } c)
        {
            var k = ToScreen(c, ImageRect(Pane));
            foreach (var (name, h) in Handles(k)) if (Math.Abs(p.X - h.X) < 10 && Math.Abs(p.Y - h.Y) < 10) return name;
            if (k.Contains(p)) return "move";
        }
        return "pan";
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var p = e.GetPosition(this);
        var props = e.GetCurrentPoint(this).Properties;
        if (!props.IsLeftButtonPressed && !props.IsMiddleButtonPressed) return;
        if (e.ClickCount == 2 && props.IsLeftButtonPressed) { SetZoom(IsFit ? 1 : 0, p); return; }
        _drag = props.IsMiddleButtonPressed ? "pan" : Hit(p);
        _last = _dragStart = p;
        _dragCrop = Crop ?? default;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (_drag == "")
        {
            Cursor = new Cursor(Hit(p) switch
            {
                "wipe" or "W" or "E" => StandardCursorType.SizeWestEast,
                "N" or "S" => StandardCursorType.SizeNorthSouth,
                "NW" or "SE" => StandardCursorType.TopLeftCorner,
                "NE" or "SW" => StandardCursorType.TopRightCorner,
                "move" => StandardCursorType.SizeAll,
                _ => StandardCursorType.Arrow,
            });
            return;
        }
        if (_drag == "pan")
        {
            if (!IsFit) { _center -= (p - _last) / Scale; Limit(); InvalidateVisual(); }
        }
        else if (_drag == "wipe")
        {
            var r = ImageRect(Pane);
            _wipe = Math.Clamp((p.X - r.X) / r.Width, 0, 1);
            InvalidateVisual();
        }
        else DragCrop((p - _dragStart) / Scale);
        _last = p;
    }

    void DragCrop(Vector d)
    {
        var c = _dragCrop;
        double x0 = c.X, y0 = c.Y, x1 = c.X + c.Width, y1 = c.Y + c.Height, W = _full.Width, H = _full.Height;
        if (_drag == "move")
        {
            double x = Math.Clamp(x0 + d.X, 0, W - c.Width), y = Math.Clamp(y0 + d.Y, 0, H - c.Height);
            Crop = new((int)Math.Round(x), (int)Math.Round(y), c.Width, c.Height);
        }
        else
        {
            if (_drag.Contains('W')) x0 = Math.Clamp(x0 + d.X, 0, x1 - 8);
            if (_drag.Contains('E')) x1 = Math.Clamp(x1 + d.X, x0 + 8, W);
            if (_drag.Contains('N')) y0 = Math.Clamp(y0 + d.Y, 0, y1 - 8);
            if (_drag.Contains('S')) y1 = Math.Clamp(y1 + d.Y, y0 + 8, H);
            if (CropAspect > 0)
            {
                double w = x1 - x0, h = y1 - y0;
                if (_drag is "N" or "S") w = h * CropAspect; else h = w / CropAspect;
                // Die gegenüberliegende Ecke bleibt stehen, am Bildrand ist Schluss.
                double maxW = _drag.Contains('W') ? x1 : W - x0, maxH = _drag.Contains('N') ? y1 : H - y0;
                double s = Math.Min(1, Math.Min(maxW / w, maxH / h));
                w *= s; h *= s;
                if (_drag.Contains('W')) x0 = x1 - w; else x1 = x0 + w;
                if (_drag.Contains('N')) y0 = y1 - h; else y1 = y0 + h;
            }
            int x = (int)Math.Round(x0), y = (int)Math.Round(y0);
            Crop = new CropRect(x, y, (int)Math.Round(x1) - x, (int)Math.Round(y1) - y).Clamp((int)W, (int)H);
        }
        CropChanged?.Invoke(Crop!.Value);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _drag = "";
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_full.Width > 0) ZoomBy(Math.Pow(1.25, e.Delta.Y), e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        ZoomChanged?.Invoke();
    }
}
