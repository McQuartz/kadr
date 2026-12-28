namespace VidF.Core;

/// <summary>
/// Verzeichnis aller Frames in Anzeigereihenfolge. Pro Frame nur Zeitstempel und Keyframe-Bit,
/// also rund 9 Byte: 216.000 Frames brauchen etwa 2 MB.
/// </summary>
public sealed class FrameIndex
{
    readonly long[] _pts;
    readonly int[] _keys;

    public FrameIndex(long[] sortedPts, int[] keys, double timeBase, double lastDuration)
    {
        if (sortedPts.Length == 0) throw new VideoException("Das Video enthält keine Bilder.");
        _pts = sortedPts;
        _keys = keys.Length > 0 && keys[0] == 0 ? keys : [0, .. keys];
        TimeBase = timeBase;
        LastDuration = lastDuration;
    }

    public int Count => _pts.Length;
    public double TimeBase { get; }
    public double LastDuration { get; }
    public ReadOnlySpan<int> Keys => _keys;
    public long Pts(int frame) => _pts[frame];

    /// <summary>Zeit seit dem ersten Frame in Sekunden.</summary>
    public double Time(int frame) => (_pts[frame] - _pts[0]) * TimeBase;
    public double Duration => Time(Count - 1) + LastDuration;
    public double FrameDuration(int frame) => frame + 1 < Count ? Time(frame + 1) - Time(frame) : LastDuration;
    public double AverageFps => Duration > 0 ? Count / Duration : 0;

    /// <summary>Wahr, wenn die Abstände zwischen Frames deutlich schwanken.</summary>
    public bool IsVariable
    {
        get
        {
            if (Count < 3) return false;
            double avg = Duration / Count; int off = 0;
            for (int i = 0; i + 1 < Count; i++)
                if (Math.Abs(FrameDuration(i) - avg) > avg * 0.2) off++;
            return off > Count / 100;
        }
    }

    /// <summary>Exakter Treffer für einen Zeitstempel oder -1.</summary>
    public int Find(long pts)
    {
        int i = Array.BinarySearch(_pts, pts);
        return i >= 0 ? i : -1;
    }

    /// <summary>Letzter Frame, der zur Zeit t schon zu sehen ist.</summary>
    public int AtTime(double seconds)
    {
        return AtPts(_pts[0] + (long)Math.Floor(seconds / TimeBase + 1e-6));
    }

    public int AtPts(long pts)
    {
        int i = Array.BinarySearch(_pts, pts);
        return Math.Clamp(i >= 0 ? i : ~i - 1, 0, Count - 1);
    }

    /// <summary>Position in Keys des letzten Keyframes an oder vor frame.</summary>
    public int KeySlot(int frame)
    {
        int i = Array.BinarySearch(_keys, frame);
        return i >= 0 ? i : ~i - 1;
    }

    public int KeyAtOrBefore(int frame) => _keys[Math.Max(0, KeySlot(frame))];

    public int NextKey(int frame)
    {
        int i = Array.BinarySearch(_keys, frame);
        i = i >= 0 ? i + 1 : ~i;
        return i < _keys.Length ? _keys[i] : Count - 1;
    }

    public int PreviousKey(int frame) => KeyAtOrBefore(Math.Max(0, frame - 1));

    /// <summary>Erster Keyframe in [from, to) oder -1.</summary>
    public int KeyIn(int from, int to)
    {
        int i = Array.BinarySearch(_keys, from);
        if (i < 0) i = ~i;
        return i < _keys.Length && _keys[i] < to ? _keys[i] : -1;
    }
}
