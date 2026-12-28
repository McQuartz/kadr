namespace VidF.Core;

/// <summary>Vorschaubilder für Filmstreifen, Raster und Ablage. Arbeitet nur ab, was gerade sichtbar ist.</summary>
public sealed class ThumbServer : IDisposable
{
    public const int MaxWidth = 240;
    readonly VideoDecoder _dec;
    readonly Converter _conv;
    readonly long _budget;
    readonly Lock _gate = new();
    readonly Dictionary<int, LinkedListNode<(int Frame, PixelImage Image)>> _map = [];
    readonly LinkedList<(int Frame, PixelImage Image)> _lru = [];
    readonly HashSet<int> _failed = [];
    readonly AutoResetEvent _wake = new(false);
    readonly CancellationTokenSource _stop = new();
    readonly Thread _thread;
    int[] _wanted = [];
    long _bytes;

    /// <summary>Kommt vom Arbeits-Thread.</summary>
    public event Action<int>? Ready;

    public ThumbServer(VideoDecoder decoder, long budget = 128L << 20)
    {
        _dec = decoder;
        _budget = budget;
        _conv = new Converter(decoder.Info);
        _thread = new Thread(Run) { IsBackground = true, Name = "Vorschaubilder", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public long Bytes { get { lock (_gate) return _bytes; } }

    public PixelImage? TryGet(int frame)
    {
        lock (_gate)
        {
            if (!_map.TryGetValue(frame, out var node)) return null;
            _lru.Remove(node);
            _lru.AddFirst(node);
            return node.Value.Image;
        }
    }

    /// <summary>Ersetzt die Wunschliste. Alte, nicht mehr sichtbare Aufträge verfallen.</summary>
    public void Want(IEnumerable<int> frames)
    {
        var list = frames.Distinct().ToArray();
        lock (_gate) _wanted = list;
        _wake.Set();
    }

    int[] Pending()
    {
        lock (_gate) return _wanted.Where(f => !_map.ContainsKey(f) && !_failed.Contains(f)).ToArray();
    }

    void Run()
    {
        while (!_stop.IsCancellationRequested)
        {
            var todo = Pending();
            if (todo.Length == 0) { _wake.WaitOne(); continue; }
            int next = Choose(todo);
            try
            {
                using var f = _dec.Get(next, _stop.Token);
                if (f == null) { lock (_gate) _failed.Add(next); continue; }
                Store(next, _conv.Convert(f, MaxWidth, fast: true));
                Ready?.Invoke(next);
            }
            catch (OperationCanceledException) { }
            catch (Exception) { lock (_gate) _failed.Add(next); }
        }
        _conv.Dispose();
        _dec.Dispose();
    }

    int Choose(int[] todo)
    {
        int best = int.MaxValue;
        foreach (int f in todo) if (f < best && _dec.CanReachForward(f)) best = f;
        if (best != int.MaxValue) return best;
        // Sonst der wichtigste, aber im selben Abschnitt der früheste: so reicht ein Durchlauf für alle.
        int key = _dec.Index.KeyAtOrBefore(todo[0]);
        return todo.Where(f => _dec.Index.KeyAtOrBefore(f) == key).Min();
    }

    void Store(int frame, PixelImage img)
    {
        lock (_gate)
        {
            if (_map.ContainsKey(frame)) return;
            _map[frame] = _lru.AddFirst((frame, img));
            _bytes += img.Data.Length;
            while (_bytes > _budget && _lru.Count > 1)
            {
                var old = _lru.Last!.Value;
                _lru.RemoveLast();
                _map.Remove(old.Frame);
                _bytes -= old.Image.Data.Length;
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _wake.Set();
        if (Thread.CurrentThread != _thread) _thread.Join(3000);
    }
}
