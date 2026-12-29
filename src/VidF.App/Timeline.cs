using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using VidF.Core;

namespace VidF.App;

/// <summary>
/// Timeline mit Lineal, Markierungen und Filmstreifen. Der Ausschnitt reicht stufenlos vom ganzen Video
/// bis zum einzelnen Frame. Gezeichnet wird nur, was sichtbar ist, egal wie lang das Video ist.
/// </summary>
public sealed class Timeline : Control
{
    const double Ruler = 24, Lane = 16, HeadH = 18, Bar = 14, Gutter = 10;
    string _drag = "";
    double _dragOffset;
    int _hover = -1;

    internal ThumbImages Images { get; set; } = new();
    public Session? Session { get; set { field = value; InvalidateVisual(); } }
    public event Action<int>? Seek;
    public event Action<int>? MarkRequested;
    /// <summary>Die sichtbaren Vorschaubilder haben sich geändert.</summary>
    public event Action<int[]>? Wanted;
    public event Action? ViewChanged;

    int[] _lastWanted = [];

    public Timeline()
    {
        ClipToBounds = true; Focusable = true; MinHeight = 120;
        _head = new Playhead(this);
        VisualChildren.Add(_head);
        LogicalChildren.Add(_head);
    }

    readonly Playhead _head;

    /// <summary>Eigene Ebene: Beim Abspielen wird nur dieser schmale Streifen neu gezeichnet, nicht der ganze Filmstreifen.</summary>
    sealed class Playhead : Control
    {
        readonly Timeline _t;
        public Playhead(Timeline t) { _t = t; IsHitTestVisible = false; }
        public override void Render(DrawingContext g) => _t.DrawPlayhead(g);
    }

    void DrawPlayhead(DrawingContext g)
    {
        if (Session is not { } s) return;
        double perFrame = W / s.ViewSpan, x = X(s.Frame + (perFrame >= 6 ? 0.5 : 0));
        var bar = BarRect;
        g.FillRectangle(Drawing.Red, new Rect(bar.X + s.Frame / (double)s.Count * bar.Width, bar.Y - 1, 1.5, Bar - 1));
        if (x > -8 && x < Bounds.Width + 8)
        {
            if (perFrame >= 12) g.DrawRectangle(null, Drawing.Pen(Drawing.Red, 2), new Rect(X(s.Frame) + 1, Track.Y + HeadH + 1, perFrame - 3, Track.Height - HeadH - 4));
            double end = perFrame >= 12 ? Track.Y + HeadH : Track.Bottom;
            g.FillRectangle(Drawing.Red, new Rect(x - 0.75, 6, 1.5, end - 6));
            var p = new StreamGeometry();
            using (var c = p.Open())
            {
                c.BeginFigure(new(x - 6, 2), true); c.LineTo(new(x + 6, 2)); c.LineTo(new(x + 6, 11)); c.LineTo(new(x, 18)); c.LineTo(new(x - 6, 11)); c.EndFigure(true);
            }
            g.DrawGeometry(Drawing.Red, null, p);
        }
        if (_hover >= 0 && _drag == "")
        {
            var t = Drawing.Text($"{Drawing.Number(_hover)}  {s.Time.Format(_hover)}", 10.5, Drawing.Ink);
            double w = t.Width + 12, hx = Math.Clamp(X(_hover) - w / 2, 2, Math.Max(2, Bounds.Width - w - 2));
            g.FillRectangle(Drawing.Gap, new Rect(hx, Ruler - 1, w, 17));
            g.DrawText(t, new(hx + 6, Ruler + 1));
        }
    }

    protected override Size ArrangeOverride(Size size) { _head.Arrange(new Rect(size)); return size; }

    double W => Math.Max(1, Bounds.Width - 2 * Gutter);
    double X(double frame) => Gutter + (frame - Session!.ViewStart) / Session.ViewSpan * W;
    double FrameAt(double x) => Session!.ViewStart + (x - Gutter) / W * Session.ViewSpan;
    Rect Track => new(0, Ruler + Lane, Bounds.Width, Math.Max(20, Bounds.Height - Ruler - Lane - Bar - 6));
    Rect BarRect => new(Gutter, Bounds.Height - Bar, W, Bar);
    double MinSpan => Math.Min(Session!.Count, Math.Max(3, W / 240));

    public void SetView(double start, double span)
    {
        if (Session is not { } s) return;
        s.ViewSpan = Math.Clamp(span, MinSpan, s.Count);
        s.ViewStart = Math.Clamp(start, 0, s.Count - s.ViewSpan);
        InvalidateVisual(); _head.InvalidateVisual();
        ViewChanged?.Invoke();
    }

    /// <summary>factor unter 1 zoomt hinein. Der Punkt x bleibt stehen, sonst der Playhead.</summary>
    public void Zoom(double factor, double? x = null)
    {
        if (Session is not { } s) return;
        double anchor = x is { } p ? FrameAt(p) : s.Frame + 0.5;
        double t = x is { } q ? (q - Gutter) / W : Math.Clamp((anchor - s.ViewStart) / s.ViewSpan, 0, 1);
        double span = Math.Clamp(s.ViewSpan * factor, MinSpan, s.Count);
        SetView(anchor - t * span, span);
    }

    /// <summary>Breite, bei der ein Vorschaubild ganz in den Streifen passt.</summary>
    public double TileWidth => Session is { } s ? Math.Clamp((Track.Height - HeadH - 2) * s.Info.Width / s.Info.Height, 24, 400) : 100;

    /// <summary>0 ist das ganze Video, 1 der einzelne Frame.</summary>
    public double ZoomLevel
    {
        get => Session is not { } s || s.Count <= MinSpan ? 0 : 1 - Math.Log(s.ViewSpan / MinSpan) / Math.Log(s.Count / MinSpan);
        set
        {
            if (Session is not { } s || s.Count <= MinSpan) return;
            Zoom(MinSpan * Math.Pow(s.Count / MinSpan, 1 - value) / s.ViewSpan);
        }
    }

    /// <summary>Blättert weiter, sobald der Playhead den Ausschnitt verlässt.</summary>
    public void Follow()
    {
        if (Session is not { } s) return;
        if (_drag != "") { _head.InvalidateVisual(); return; }
        double f = s.Frame, a = s.ViewStart, b = a + s.ViewSpan;
        if (f < a) SetView(f + 1 - s.ViewSpan * (a - f <= 2 ? 0.95 : 0.5), s.ViewSpan);
        else if (f + 1 > b) SetView(f - s.ViewSpan * (f + 1 - b <= 2 ? 0.05 : 0.5), s.ViewSpan);
        else _head.InvalidateVisual();
    }

    static readonly int[] Nice = [1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 14400, 36000];

    public override void Render(DrawingContext g)
    {
        g.FillRectangle(Drawing.Panel, new Rect(Bounds.Size));
        if (Session is not { } s) return;
        double a = s.ViewStart, b = a + s.ViewSpan, perFrame = W / s.ViewSpan;
        DrawRuler(g, s, a, b, perFrame);
        using (g.PushClip(new Rect(0, 0, Bounds.Width, Bounds.Height - Bar - 4)))
        {
            DrawTrack(g, s, a, b, perFrame);
            DrawMarks(g, s, a, b, perFrame);
        }
        DrawBar(g, s);
    }

    void DrawRuler(DrawingContext g, Session s, double a, double b, double perFrame)
    {
        g.FillRectangle(Drawing.Head, new Rect(0, 0, Bounds.Width, Ruler));
        double fps = s.Index.AverageFps;
        bool frames = perFrame * fps > 900;
        // Weit hineingezoomt zählt das Lineal Frames, sonst Zeit.
        int step = frames ? Nice.First(n => n * perFrame >= 64) : 0;
        double seconds = frames ? 0 : Nice.Cast<int?>().FirstOrDefault(n => n * fps * perFrame >= 96) ?? 72000;
        var line = Drawing.Pen(Drawing.Dim);
        var faint = Drawing.Pen(Drawing.Line);
        double unit = frames ? step : seconds * (s.Time.Variable ? fps : s.Time.Base);
        int minor = frames ? Math.Min(step, 5) : unit * perFrame > 200 ? 10 : 5;
        for (double k = Math.Floor(a / unit); k * unit <= b; k++)
        {
            double x = Math.Round(X(k * unit)) + 0.5;
            for (int i = 1; i < minor; i++) { double m = X((k + i / (double)minor) * unit); g.DrawLine(faint, new(m, Ruler - 5), new(m, Ruler)); }
            g.DrawLine(line, new(x, Ruler - 9), new(x, Ruler));
            int f = (int)Math.Round(k * unit);
            if (f < 0 || f >= s.Count) continue;
            // Bei schwankender Bildrate steht die echte Zeit des Frames da, nicht eine gerechnete.
            var t = Drawing.Text(frames ? Drawing.Number(f) : s.Time.Format(f), 10.5, Drawing.Dim);
            g.DrawText(t, new(x + 4, 4));
        }
    }

    void DrawTrack(DrawingContext g, Session s, double a, double b, double perFrame)
    {
        var track = Track;
        double x0 = Math.Max(0, X(0)), x1 = Math.Min(Bounds.Width, X(s.Count));
        g.FillRectangle(Drawing.Clip, new Rect(x0, track.Y, x1 - x0, track.Height));
        var film = new Rect(track.X, track.Y + HeadH, track.Width, track.Height - HeadH - 2);
        double ideal = TileWidth;
        double raw = ideal / perFrame;
        int step = raw <= 2.1 ? 1 : (int)Math.Min(1 << 28, Math.Pow(2, Math.Round(Math.Log2(raw))));
        double width = step * perFrame;
        var wanted = new List<int>();
        var gap = Drawing.Pen(Drawing.Field);
        for (long i = (long)(a / step); i * step < Math.Min(b, s.Count); i++)
        {
            int f = (int)(i * step), show = step == 1 ? f : s.Index.KeyIn(f, (int)Math.Min(s.Count, (long)f + step));
            if (show < 0) show = f;
            wanted.Add(show);
            double left = X(f), right = Math.Min(X(s.Count), left + width);
            var box = new Rect(left, film.Y, Math.Max(1, right - left - 1), film.Height);
            if (step == 1 && width > ideal * 1.3) { g.FillRectangle(Drawing.Field, box); }
            if (Images.Get(s.Thumbs, show) is { } img)
            {
                if (step == 1 && width > ideal * 1.3) Drawing.Contain(g, img, box); else Drawing.Cover(g, img, box);
            }
            else g.FillRectangle(Drawing.Field, box);
            if (step == 1 && s.Duplicates is { } d && d[f]) g.FillRectangle(new SolidColorBrush(Colors.Black, 0.55), box);
        }
        Announce(wanted, s.Frame);

        // Szenen erscheinen als einzelne Clips, wie nach einer Schnitterkennung im Schnittprogramm.
        g.FillRectangle(Drawing.ClipHead, new Rect(x0, track.Y, x1 - x0, HeadH));
        var cuts = s.Cuts;
        int c = Array.BinarySearch(cuts, (int)a);
        if (c < 0) c = ~c;
        double lastCut = -10;
        for (; c < cuts.Length && cuts[c] < b; c++)
        {
            double x = X(cuts[c]);
            if (x - lastCut < 3) continue;
            lastCut = x;
            g.FillRectangle(Drawing.Gap, new Rect(x - 1, track.Y, 2, track.Height));
        }
        var name = Drawing.Text(s.Name, 10.5, Brushes.White);
        name.MaxTextWidth = Math.Max(10, x1 - x0 - 16); name.MaxLineCount = 1; name.Trimming = TextTrimming.CharacterEllipsis;
        using (g.PushClip(new Rect(x0, track.Y, x1 - x0, HeadH))) g.DrawText(name, new(x0 + 6, track.Y + (HeadH - name.Height) / 2));

        if (s.HasRange)
        {
            var (from, to) = s.Range;
            double r0 = X(from), r1 = X(to + 1);
            var shade = new SolidColorBrush(Colors.Black, 0.5);
            if (r0 > x0) g.FillRectangle(shade, new Rect(x0, track.Y, Math.Min(r0, x1) - x0, track.Height));
            if (r1 < x1) g.FillRectangle(shade, new Rect(Math.Max(r1, x0), track.Y, x1 - Math.Max(r1, x0), track.Height));
            g.FillRectangle(new SolidColorBrush(Color.FromRgb(0x5a, 0xa7, 0xf0), 0.22), new Rect(r0, 0, Math.Max(2, r1 - r0), Ruler));
            g.FillRectangle(Drawing.Blue, new Rect(r0, 0, 2, Ruler));
            g.FillRectangle(Drawing.Blue, new Rect(Math.Max(r0 + 2, r1 - 2), 0, 2, Ruler));
        }
    }

    void Announce(List<int> frames, int near)
    {
        var w = frames.OrderBy(f => Math.Abs((long)f - near)).ToArray();
        if (w.AsSpan().SequenceEqual(_lastWanted)) return;
        _lastWanted = w;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => Wanted?.Invoke(w));
    }

    void DrawMarks(DrawingContext g, Session s, double a, double b, double perFrame)
    {
        double last = -10, y = Ruler + 3;
        foreach (int m in s.Marks)
        {
            if (m + 1 < a) continue;
            if (m > b) break;
            double x = X(m + 0.5);
            if (x - last < 2) continue;
            last = x;
            var f = new StreamGeometry();
            using (var c = f.Open())
            {
                c.BeginFigure(new(x - 4, y), true); c.LineTo(new(x + 4, y)); c.LineTo(new(x + 4, y + 6)); c.LineTo(new(x, y + 11)); c.LineTo(new(x - 4, y + 6)); c.EndFigure(true);
            }
            g.DrawGeometry(Drawing.Flag, null, f);
            if (perFrame >= 12) g.DrawRectangle(null, Drawing.Pen(Drawing.Flag, 2), new Rect(X(m) + 1, Track.Y + HeadH + 1, perFrame - 3, Track.Height - HeadH - 4));
        }
    }

    /// <summary>Übersicht über das ganze Video: verschieben in der Mitte, zoomen an den Enden.</summary>
    void DrawBar(DrawingContext g, Session s)
    {
        var r = BarRect;
        g.FillRectangle(Drawing.Field, new Rect(0, r.Y - 4, Bounds.Width, Bar + 4));
        var h = Handle(s);
        g.DrawRectangle(Drawing.Line, null, h, 4, 4);
        double last = -10;
        foreach (int m in s.Marks)
        {
            double x = r.X + m / (double)s.Count * r.Width;
            if (x - last < 2) continue;
            last = x;
            g.FillRectangle(Drawing.Flag, new Rect(x, r.Y + 1, 1.5, Bar - 5));
        }
        foreach (double x in new[] { h.X + 5, h.Right - 5 }) g.DrawEllipse(null, Drawing.Pen(Drawing.Dim, 1.5), new Point(x, h.Center.Y), 2.5, 2.5);
    }

    Rect Handle(Session s)
    {
        var r = BarRect;
        double w = Math.Max(28, s.ViewSpan / s.Count * r.Width), room = s.Count - s.ViewSpan;
        return new Rect(r.X + (room <= 0 ? 0 : s.ViewStart / room * (r.Width - w)), r.Y, w, Bar - 3);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Session is not { } s) return;
        Focus();
        var p = e.GetPosition(this);
        var h = Handle(s);
        if (p.Y >= BarRect.Y - 3)
        {
            if (e.ClickCount == 2) { SetView(0, s.Count); return; }
            _drag = Math.Abs(p.X - h.X - 5) < 7 ? "left" : Math.Abs(p.X - h.Right + 5) < 7 ? "right" : h.Contains(p) ? "bar" : "";
            if (_drag == "") { SetView((p.X - Gutter) / W * s.Count - s.ViewSpan / 2, s.ViewSpan); _drag = "bar"; h = Handle(s); }
            _dragOffset = p.X - h.X;
        }
        else if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed || e.ClickCount == 2)
        {
            MarkRequested?.Invoke(Frame(p.X));
            return;
        }
        else { _drag = "seek"; Seek?.Invoke(Frame(p.X)); }
        e.Pointer.Capture(this);
    }

    int Frame(double x) => (int)Math.Clamp(Math.Floor(FrameAt(x)), 0, Session!.Count - 1);

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Session is not { } s) return;
        var p = e.GetPosition(this);
        _hover = p.Y < BarRect.Y - 4 && p.X >= X(0) && p.X < X(s.Count) ? Frame(p.X) : -1;
        double room = BarRect.Width - Handle(s).Width, end = s.ViewStart + s.ViewSpan;
        switch (_drag)
        {
            case "seek":
                // Am Rand weiterscrollen, damit man über den Ausschnitt hinaus ziehen kann.
                if (p.X > Bounds.Width - 4) SetView(s.ViewStart + s.ViewSpan * 0.03, s.ViewSpan);
                else if (p.X < 4) SetView(s.ViewStart - s.ViewSpan * 0.03, s.ViewSpan);
                Seek?.Invoke(Frame(p.X));
                break;
            case "bar": if (room > 0) SetView((p.X - _dragOffset - Gutter) / room * (s.Count - s.ViewSpan), s.ViewSpan); break;
            case "left": { double a = Math.Clamp((p.X - Gutter) / W * s.Count, 0, end - MinSpan); SetView(a, end - a); break; }
            case "right": SetView(s.ViewStart, Math.Clamp((p.X - Gutter) / W * s.Count, s.ViewStart + MinSpan, s.Count) - s.ViewStart); break;
        }
        _head.InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _drag = "";
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _hover = -1; _head.InvalidateVisual(); }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Session is not { } s) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Alt)) Zoom(Math.Pow(0.8, e.Delta.Y), e.GetPosition(this).X);
        else SetView(s.ViewStart - (e.Delta.Y + e.Delta.X) * s.ViewSpan * 0.12, s.ViewSpan);
        e.Handled = true;
    }
}
