using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VidF.Core;

namespace VidF.App;

/// <summary>Ein geöffnetes Video mit allem, was der Nutzer daran eingestellt hat.</summary>
public sealed class Session : IDisposable
{
    readonly VideoDecoder _source;
    readonly Stack<ImmutableSortedSet<int>> _undo = new();
    readonly Stack<ImmutableSortedSet<int>> _redo = new();
    int[] _visible = [];

    public string Path => _source.Info.Path;
    public string Name => System.IO.Path.GetFileName(Path);
    public VideoInfo Info => _source.Info;
    public FrameIndex Index => _source.Index;
    public VideoDecoder Source => _source;
    public Timecode Time { get; }
    public int Count => Index.Count;

    public int Frame { get; set; }
    public ImmutableSortedSet<int> Marks { get; private set; } = [];
    public int? In { get; set; }
    public int? Out { get; set; }
    public int? Pinned { get; set; }
    public CropRect? Crop { get; set; }
    /// <summary>Sichtbarer Ausschnitt der Timeline in Frames.</summary>
    public double ViewStart { get; set; }
    public double ViewSpan { get; set; }

    public Analysis? Analysis { get; private set; }
    public int[] Cuts { get; private set; } = [];
    public bool[]? Duplicates { get; private set; }
    public int DuplicateCount { get; private set; }
    public bool HideDuplicates { get; set; }

    public FrameServer? Frames { get; private set; }
    public ThumbServer? Thumbs { get; private set; }

    Session(VideoDecoder source)
    {
        _source = source;
        Time = new Timecode(source.Index);
        ViewSpan = Count;
        Restore();
        if (Analysis.Load(Info, Count) is { } a) SetAnalysis(a);
    }

    public static Task<Session> OpenAsync(string path, IProgress<double> progress, CancellationToken ct) =>
        Task.Run(() => new Session(VideoDecoder.Open(path, 1, progress, ct)), ct);

    /// <summary>Nur das aktive Video hält Decoder und Bildspeicher.</summary>
    public void Activate()
    {
        if (Frames != null) return;
        Frames = new FrameServer(_source.Fork(0), FrameServer.DefaultBudget);
        Thumbs = new ThumbServer(_source.Fork(Math.Clamp(Environment.ProcessorCount / 2, 1, 4)));
    }

    public void Deactivate()
    {
        var f = Frames; var t = Thumbs;
        Frames = null; Thumbs = null;
        if (f != null) Task.Run(f.Dispose);
        if (t != null) Task.Run(t.Dispose);
    }

    public (int From, int To) Range
    {
        get
        {
            int a = In ?? 0, b = Out ?? Count - 1;
            return a <= b ? (a, b) : (b, a);
        }
    }
    public bool HasRange => In != null || Out != null;

    public void SetMarks(IEnumerable<int> frames)
    {
        var next = frames.ToImmutableSortedSet();
        if (next.SetEquals(Marks)) return;
        _undo.Push(Marks);
        _redo.Clear();
        Marks = next;
        Store();
    }

    public void ToggleMark(int frame) => SetMarks(Marks.Contains(frame) ? Marks.Remove(frame) : Marks.Add(frame));

    public bool Undo() => Move(_undo, _redo);
    public bool Redo() => Move(_redo, _undo);

    bool Move(Stack<ImmutableSortedSet<int>> from, Stack<ImmutableSortedSet<int>> to)
    {
        if (!from.TryPop(out var m)) return false;
        to.Push(Marks);
        Marks = m;
        Store();
        return true;
    }

    public void SetAnalysis(Analysis a)
    {
        Analysis = a;
        Cuts = a.Cuts();
        Duplicates = a.Duplicates();
        DuplicateCount = Duplicates.Count(d => d);
        _visible = [.. Enumerable.Range(0, Count).Where(i => !Duplicates[i])];
    }

    bool Skipping => HideDuplicates && Duplicates != null;
    public bool IsHidden(int frame) => Skipping && Duplicates![frame];

    /// <summary>Verschiebt um n sichtbare Frames.</summary>
    public int Step(int from, int n)
    {
        if (!Skipping) return Math.Clamp(from + n, 0, Count - 1);
        int i = Array.BinarySearch(_visible, from);
        if (i < 0) i = n > 0 ? ~i - 1 : ~i;
        return _visible[Math.Clamp(i + n, 0, _visible.Length - 1)];
    }

    /// <summary>Alle sichtbaren Frames, ohne sie zu kopieren.</summary>
    public IReadOnlyList<int> VisibleFrames => Skipping ? _visible : new Counting(Count);

    public int NextCut(int f) { foreach (int c in Cuts) if (c > f) return c; return Count - 1; }
    public int PreviousCut(int f) { for (int i = Cuts.Length - 1; i >= 0; i--) if (Cuts[i] < f) return Cuts[i]; return 0; }

    public int[] SceneStarts => Cuts.Length > 0 && Cuts[0] == 0 ? Cuts : [0, .. Cuts];

    sealed record Saved(int Count, int Frame, int[] Marks, int? In, int? Out);

    string StatePath
    {
        get
        {
            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{System.IO.Path.GetFullPath(Path)}|{Info.FileSize}")))[..32];
            return System.IO.Path.Combine(CrashLog.Folder, "videos", id + ".json");
        }
    }

    public void Store()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(StatePath)!);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(new Saved(Count, Frame, [.. Marks], In, Out)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    void Restore()
    {
        try
        {
            if (!File.Exists(StatePath)) return;
            var s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(StatePath));
            if (s == null || s.Count != Count) return;
            bool Ok(int f) => f >= 0 && f < Count;
            Marks = s.Marks.Where(Ok).ToImmutableSortedSet();
            Frame = Ok(s.Frame) ? s.Frame : 0;
            In = s.In is { } a && Ok(a) ? a : null;
            Out = s.Out is { } b && Ok(b) ? b : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public void Dispose()
    {
        Store();
        Deactivate();
        _source.Dispose();
    }
}

/// <summary>Die Zahlen 0 bis n-1 als Liste, ohne Speicher zu belegen.</summary>
public sealed class Counting(int n) : IReadOnlyList<int>
{
    public int this[int index] => index;
    public int Count => n;
    public IEnumerator<int> GetEnumerator() => Enumerable.Range(0, n).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Timecode wie im Schnittprogramm (Stunden:Minuten:Sekunden:Frames). Bei schwankender Bildrate
/// gibt es keine festen Frames pro Sekunde, dann stehen hinten Millisekunden.
/// </summary>
public sealed class Timecode(FrameIndex index)
{
    public bool Variable { get; } = index.IsVariable;
    public int Base { get; } = Math.Max(1, (int)Math.Round(index.AverageFps));

    public string Format(int frame)
    {
        if (Variable)
        {
            long ms = (long)Math.Round(index.Time(frame) * 1000);
            return $"{ms / 3600000:D2}:{ms / 60000 % 60:D2}:{ms / 1000 % 60:D2}.{ms % 1000:D3}";
        }
        int s = frame / Base;
        return $"{s / 3600:D2}:{s / 60 % 60:D2}:{s % 60:D2}:{(frame % Base).ToString(Base > 100 ? "D3" : "D2")}";
    }

    /// <summary>Versteht Framenummer (1234), Sprung (+10), Zeit (1:23 oder 1:23.5) und Timecode (00:01:23:12).</summary>
    public int? Parse(string text, int current)
    {
        text = text.Trim().Replace(',', '.').Replace(" ", "");
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (text.Length == 0) return null;
        long target;
        if (text[0] is '+' or '-' && int.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, inv, out int jump)) target = (long)current + jump;
        else if (!text.Contains(':'))
        {
            // Tausenderpunkte wie in 104.237 erlauben, 12.5 aber nicht als Framenummer lesen.
            var parts = text.Split('.');
            if (parts.Skip(1).Any(p => p.Length != 3) || !long.TryParse(string.Concat(parts), System.Globalization.NumberStyles.None, inv, out long n)) return null;
            target = n - 1;
        }
        else
        {
            var p = text.Split(':');
            bool frames = p.Length == 4 && !Variable;
            double sec = 0;
            foreach (var x in frames ? p[..3] : p)
            {
                if (!double.TryParse(x, System.Globalization.NumberStyles.AllowDecimalPoint, inv, out double v)) return null;
                sec = sec * 60 + v;
            }
            if (frames)
            {
                if (!int.TryParse(p[3], System.Globalization.NumberStyles.None, inv, out int ff)) return null;
                target = (long)Math.Round(sec * Base) + ff;
            }
            else target = sec > index.Duration ? index.Count - 1 : index.AtTime(sec);
        }
        return (int)Math.Clamp(target, 0, index.Count - 1);
    }
}
