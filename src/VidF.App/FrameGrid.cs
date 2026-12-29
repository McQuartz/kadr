using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;

namespace VidF.App;

/// <summary>Raster beliebig vieler Frames. Es gibt keine Elemente pro Frame, gezeichnet werden nur sichtbare Felder.</summary>
public sealed class FrameGrid : Control
{
    const double Pad = 8, LabelH = 20;
    double _offset;
    int _anchor = -1;
    int[] _lastWanted = [];

    internal ThumbImages Images { get; set; } = new();
    public Session? Session { get; set; }
    public IReadOnlyList<int> Items { get; private set; } = [];
    public ScrollBar? Bar { get; set { field = value; if (value != null) value.Scroll += (_, _) => { _offset = value.Value; InvalidateVisual(); }; } }
    public double TileWidth { get; set { field = value; KeepVisible(); } } = 168;

    public event Action<int>? Seek;
    public event Action<int>? Open;
    public event Action<IReadOnlyList<int>, bool>? MarkRequested;
    public event Action<int[]>? Wanted;

    public FrameGrid() { ClipToBounds = true; Focusable = true; }

    int Columns => Math.Max(1, (int)((Bounds.Width - Pad) / (TileWidth + Pad)));
    double CellW => (Bounds.Width - Pad) / Columns;
    double ImageH => (CellW - Pad) * (Session is { } s ? Math.Clamp(s.Info.Height / (double)s.Info.Width, 0.3, 1.8) : 0.5625);
    double CellH => ImageH + LabelH + Pad;
    double MaxOffset => Math.Max(0, Math.Ceiling(Items.Count / (double)Columns) * CellH + Pad - Bounds.Height);

    public void SetItems(IReadOnlyList<int> items) { Items = items; _anchor = -1; KeepVisible(); }

    int IndexOf(int frame)
    {
        int lo = 0, hi = Items.Count - 1;
        while (lo < hi) { int m = (lo + hi + 1) / 2; if (Items[m] <= frame) lo = m; else hi = m - 1; }
        return Items.Count == 0 ? -1 : lo;
    }

    public void KeepVisible()
    {
        if (Session is not { } s || Bounds.Height <= 0) return;
        int i = IndexOf(s.Frame);
        if (i >= 0)
        {
            double y = Pad + i / Columns * CellH;
            if (y - Pad < _offset) _offset = y - Pad;
            else if (y + CellH > _offset + Bounds.Height) _offset = y + CellH - Bounds.Height;
        }
        Scroll(_offset);
    }

    void Scroll(double to)
    {
        _offset = Math.Clamp(to, 0, MaxOffset);
        if (Bar is { } b)
        {
            b.Maximum = MaxOffset; b.ViewportSize = Bounds.Height; b.LargeChange = Bounds.Height; b.SmallChange = CellH; b.Value = _offset;
        }
        InvalidateVisual();
    }

    public bool Navigate(Key key)
    {
        if (Session is not { } s || Items.Count == 0) return false;
        int page = Math.Max(1, (int)(Bounds.Height / CellH)) * Columns;
        int d = key switch { Key.Left => -1, Key.Right => 1, Key.Up => -Columns, Key.Down => Columns, Key.PageUp => -page, Key.PageDown => page, _ => 0 };
        if (d == 0) return false;
        Seek?.Invoke(Items[Math.Clamp(IndexOf(s.Frame) + d, 0, Items.Count - 1)]);
        return true;
    }

    public override void Render(DrawingContext g)
    {
        g.FillRectangle(Drawing.Field, new Rect(Bounds.Size));
        if (Session is not { } s) return;
        if (Items.Count == 0)
        {
            var t = Drawing.Text("Hier gibt es noch keine Frames. Wähl oben einen anderen Abstand.", 12, Drawing.Dim);
            g.DrawText(t, new((Bounds.Width - t.Width) / 2, Bounds.Height / 2));
            return;
        }
        int cols = Columns, first = (int)(_offset / CellH) * cols, last = Math.Min(Items.Count, first + ((int)(Bounds.Height / CellH) + 2) * cols);
        int current = IndexOf(s.Frame);
        var wanted = new int[Math.Max(0, last - first)];
        for (int i = first; i < last; i++)
        {
            int f = wanted[i - first] = Items[i];
            var box = new Rect(Pad + i % cols * CellW, Pad + i / cols * CellH - _offset, CellW - Pad, ImageH);
            g.FillRectangle(Drawing.Gap, box);
            if (Images.Get(s.Thumbs, f) is { } img) Drawing.Contain(g, img, box);
            bool marked = s.Marks.Contains(f), here = i == current && f == s.Frame;
            g.DrawText(Drawing.Text(Drawing.Number(f), 10.5, here ? Brushes.White : Drawing.Dim), new(box.X + 2, box.Bottom + 3));
            if (box.Width > 130)
            {
                var t = Drawing.Text(s.Time.Format(f), 10.5, Drawing.Dim);
                g.DrawText(t, new(box.Right - t.Width - 2, box.Bottom + 3));
            }
            if (marked)
            {
                g.FillRectangle(Drawing.Flag, new Rect(box.Right - 18, box.Y, 18, 18));
                g.DrawLine(Drawing.Pen(Drawing.Gap, 2), new(box.Right - 14, box.Y + 9), new(box.Right - 10.5, box.Y + 13));
                g.DrawLine(Drawing.Pen(Drawing.Gap, 2), new(box.Right - 10.5, box.Y + 13), new(box.Right - 4, box.Y + 5));
            }
            if (here) g.DrawRectangle(null, Drawing.Pen(Drawing.Red, 2), box.Inflate(1));
        }
        if (!wanted.AsSpan().SequenceEqual(_lastWanted))
        {
            _lastWanted = wanted;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Wanted?.Invoke(wanted));
        }
    }

    public void Reannounce() { _lastWanted = []; InvalidateVisual(); }

    int HitItem(Point p)
    {
        int c = (int)((p.X - Pad / 2) / CellW), r = (int)((p.Y + _offset - Pad / 2) / CellH);
        int i = r * Columns + c;
        return p.X < 0 || c < 0 || c >= Columns || i < 0 || i >= Items.Count ? -1 : i;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var p = e.GetPosition(this);
        int i = HitItem(p);
        if (i < 0 || Session is not { } s) return;
        int f = Items[i];
        double right = Pad + i % Columns * CellW + CellW - Pad, top = Pad + i / Columns * CellH - _offset;
        bool corner = p.X > right - 24 && p.Y < top + 24;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _anchor >= 0)
        {
            int a = Math.Min(_anchor, i), b = Math.Max(_anchor, i);
            MarkRequested?.Invoke([.. Enumerable.Range(a, b - a + 1).Select(k => Items[k])], true);
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) || corner || e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
            MarkRequested?.Invoke([f], !s.Marks.Contains(f));
        else if (e.ClickCount == 2) Open?.Invoke(f);
        else Seek?.Invoke(f);
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _anchor = i;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Scroll(_offset - e.Delta.Y * Math.Max(60, CellH * 0.6));
        e.Handled = true;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e) { base.OnSizeChanged(e); KeepVisible(); }
}
