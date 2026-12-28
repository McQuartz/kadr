namespace VidF.Core;

/// <summary>
/// Hält decodierte Frames bis zu einer Obergrenze in Byte. Ist sie erreicht, fliegt zuerst,
/// was am weitesten von der aktuellen Position weg ist. Nur vom Decoder-Thread benutzt.
/// </summary>
public sealed class FrameCache(long budget) : IDisposable
{
    const int MaxFrames = 3000;
    readonly SortedList<int, DecodedFrame> _frames = [];

    public long Budget => budget;
    public long Bytes { get; private set; }
    public int Count => _frames.Count;
    public bool Contains(int frame) => _frames.ContainsKey(frame);
    public DecodedFrame? Get(int frame) => _frames.GetValueOrDefault(frame);

    /// <summary>Übernimmt den Frame. Er kann sofort wieder fliegen, wenn er zu weit weg ist.</summary>
    public void Add(DecodedFrame f, int center)
    {
        if (!_frames.TryAdd(f.Index, f)) { f.Dispose(); return; }
        Bytes += f.Bytes;
        while (_frames.Count > 1 && (Bytes > budget || _frames.Count > MaxFrames))
        {
            int lo = _frames.Keys[0], hi = _frames.Keys[^1];
            int at = center - lo > hi - center ? 0 : _frames.Count - 1;
            var old = _frames.Values[at];
            _frames.RemoveAt(at);
            Bytes -= old.Bytes;
            old.Dispose();
        }
    }

    public void Dispose()
    {
        foreach (var f in _frames.Values) f.Dispose();
        _frames.Clear();
        Bytes = 0;
    }
}
