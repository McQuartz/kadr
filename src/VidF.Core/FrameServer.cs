namespace VidF.Core;

/// <param name="Frame">Angefragter Frame.</param>
/// <param name="Actual">Tatsächlich gezeigter Frame. Weicht nur ab, wenn Approximate gilt oder der Frame im Video fehlt.</param>
/// <param name="Approximate">Vorläufiges Bild, das exakte folgt.</param>
public sealed record FrameReady(int Frame, int Actual, PixelImage Image, bool Approximate);

/// <summary>
/// Liefert Bilder für die große Vorschau. Es zählt immer nur die neueste Anfrage: Beim schnellen Ziehen
/// stauen sich keine alten Aufträge. In Ruhe wird in Laufrichtung vorgeladen.
/// </summary>
public sealed class FrameServer : IDisposable
{
    const int LookAhead = 30;
    readonly VideoDecoder _dec;
    readonly Converter _conv;
    readonly FrameCache _cache;
    readonly Dictionary<int, int> _missing = [];
    readonly AutoResetEvent _wake = new(false);
    readonly CancellationTokenSource _stop = new();
    readonly Thread _thread;
    volatile int _target = -1;
    volatile int _direction = 1;
    bool _reduced;
    int _shown = -1;
    long _lastPresent;
    long _cacheBytes;

    public event Action<FrameReady>? Ready;
    public event Action<string>? Failed;

    /// <summary>
    /// Breite der Vorschau auf dem Bildschirm. In Bewegung reicht diese Größe, das volle Bild folgt beim Stehenbleiben.
    /// 0 heißt immer volle Größe.
    /// </summary>
    public int PreviewWidth { get => _previewWidth; set { if (_previewWidth != value) { _previewWidth = value; _wake.Set(); } } }
    volatile int _previewWidth;

    public long CacheBytes => Interlocked.Read(ref _cacheBytes);

    /// <summary>Ein Zehntel des Arbeitsspeichers, mindestens 256 MB und höchstens 1 GB.</summary>
    public static long DefaultBudget =>
        Math.Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 10, 256L << 20, 1L << 30);

    public FrameServer(VideoDecoder decoder, long budget)
    {
        _dec = decoder;
        _conv = new Converter(decoder.Info);
        _cache = new FrameCache(budget);
        _thread = new Thread(Run) { IsBackground = true, Name = "Vorschau" };
        _thread.Start();
    }

    public void Request(int frame)
    {
        int old = _target;
        if (frame == old) return;
        _direction = old >= 0 && frame < old ? -1 : 1;
        _target = frame;
        _wake.Set();
    }

    void Run()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                int t = _target;
                if (t >= 0 && t != _shown)
                {
                    if (!TryPresent(t)) DecodeTo(t);
                }
                else if (t >= 0 && _reduced && Environment.TickCount64 - _lastPresent > 100) Refine(t);
                else if (t < 0 || !Prefetch(t)) _wake.WaitOne(_reduced ? 30 : Timeout.Infinite);
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                _shown = _target;
                Failed?.Invoke(e is VideoException ? e.Message : "Dieser Frame lässt sich nicht lesen: " + e.Message);
            }
        }
        _cache.Dispose();
        _conv.Dispose();
        _dec.Dispose();
    }

    int Resolve(int frame) => _missing.GetValueOrDefault(frame, frame);

    bool TryPresent(int t)
    {
        var f = _cache.Get(Resolve(t));
        if (f == null) return false;
        Present(t, f, false);
        _shown = t;
        return true;
    }

    void Present(int t, DecodedFrame f, bool approximate)
    {
        int max = _previewWidth;
        bool small = max > 0 && _dec.Info.Width > max * 1.25;
        Ready?.Invoke(new FrameReady(t, f.Index, _conv.Convert(f, small ? max : 0, small), approximate));
        _reduced = small && !approximate;
        _lastPresent = Environment.TickCount64;
    }

    void Refine(int t)
    {
        _reduced = false;
        if (_cache.Get(Resolve(t)) is { } f) Ready?.Invoke(new FrameReady(t, f.Index, _conv.Convert(f), false));
    }

    void Store(DecodedFrame f)
    {
        _cache.Add(f, _target);
        Interlocked.Exchange(ref _cacheBytes, _cache.Bytes);
    }

    void DecodeTo(int t)
    {
        bool jumped = !_dec.CanReachForward(t);
        var f = jumped ? _dec.SeekBefore(t, _stop.Token) : _dec.Next(_stop.Token);
        int last = -1;
        while (f != null)
        {
            int i = last = f.Index;
            if (i > t) _missing[t] = i;
            if (i >= t)
            {
                Present(t, f, false);
                _shown = t;
                Store(f);
                return;
            }
            // Beim Ziehen lieber sofort ein nahes Bild zeigen als gar keins.
            if (jumped && Environment.TickCount64 - _lastPresent > 60) Present(t, f, true);
            jumped = false;
            Store(f);
            int now = _target;
            if (now != t)
            {
                if (TryPresent(now) || !_dec.CanReachForward(now)) return;
                t = now;
            }
            f = _dec.Next(_stop.Token);
        }
        // Ende erreicht, der Frame fehlt im Video: letzter lesbarer Frame davor.
        if (last < 0 || _cache.Get(last) is not { } end)
            throw new VideoException("An dieser Stelle ist das Video beschädigt.");
        _missing[t] = last;
        Present(t, end, false);
        _shown = t;
    }

    /// <summary>Lädt einen Schritt vor. Liefert false, wenn nichts mehr zu tun ist.</summary>
    bool Prefetch(int t)
    {
        var here = _cache.Get(Resolve(t));
        if (here == null) return false;
        int room = (int)Math.Clamp(_cache.Budget / Math.Max(1, here.Bytes) / 3, 0, LookAhead);
        int dir = _direction, m = -1;
        for (int k = 1; k <= room; k++)
        {
            int i = t + dir * k;
            if (i < 0 || i >= _dec.Index.Count) break;
            if (!_cache.Contains(Resolve(i))) { m = i; break; }
        }
        if (m < 0 || _missing.ContainsKey(m)) return false;
        var f = _dec.CanReachForward(m) ? _dec.Next(_stop.Token) : _dec.SeekBefore(m, _stop.Token);
        while (f != null)
        {
            int i = f.Index;
            if (i > m) _missing[m] = i;
            Store(f);
            if (i >= m || _target != t) return true;
            f = _dec.Next(_stop.Token);
        }
        _missing[m] = Resolve(t);
        return true;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _wake.Set();
        if (Thread.CurrentThread != _thread) _thread.Join(3000);
    }
}
