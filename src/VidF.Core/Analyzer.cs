using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using FFmpeg.AutoGen;

namespace VidF.Core;

/// <summary>Messwerte pro Frame. NaN heißt: noch nicht untersucht.</summary>
public sealed class Analysis
{
    /// <summary>Mittlerer Farbunterschied zum vorigen Frame, 0 bis 255.</summary>
    public float[] Change { get; }
    /// <summary>Größter Unterschied in einem kleinen Bildblock. Auch ein Mauszeiger fällt damit auf.</summary>
    public float[] Detail { get; }
    /// <summary>Varianz der Kanten: je höher, desto schärfer.</summary>
    public float[] Sharpness { get; }

    public Analysis(int count)
    {
        Change = New(count); Detail = New(count); Sharpness = New(count);
        static float[] New(int n) { var a = new float[n]; Array.Fill(a, float.NaN); return a; }
    }

    public bool IsComplete(int from, int to)
    {
        for (int i = from; i <= to; i++) if (float.IsNaN(Sharpness[i])) return false;
        return true;
    }

    /// <summary>Erste Frames neuer Szenen. Ein Schnitt muss deutlich aus der Bewegung ringsum herausstechen.</summary>
    public int[] Cuts(float threshold = 12)
    {
        var cuts = new List<int>();
        for (int i = 1; i < Change.Length; i++)
        {
            float c = Change[i];
            if (!(c >= threshold)) continue;
            float sum = 0; int n = 0; bool peak = true;
            for (int k = Math.Max(1, i - 6); k <= Math.Min(Change.Length - 1, i + 6); k++)
            {
                if (k == i || float.IsNaN(Change[k])) continue;
                if (Math.Abs(k - i) <= 2 && Change[k] > c) peak = false;
                sum += Change[k]; n++;
            }
            if (peak && c >= 3 * (n > 0 ? sum / n : 0) && (cuts.Count == 0 || i - cuts[^1] >= 5)) cuts.Add(i);
        }
        return [.. cuts];
    }

    /// <summary>Frames, die praktisch gleich aussehen wie ihr Vorgänger.</summary>
    public bool[] Duplicates(float threshold = 2.0f)
    {
        var d = new bool[Detail.Length];
        for (int i = 1; i < d.Length; i++) d[i] = Detail[i] <= threshold;
        return d;
    }

    public int Sharpest(int from, int to)
    {
        int best = from; float v = float.MinValue;
        for (int i = from; i <= to; i++) if (Sharpness[i] > v) { v = Sharpness[i]; best = i; }
        return best;
    }

    static string CachePath(VideoInfo info)
    {
        var fi = new FileInfo(info.Path);
        var id = $"1|{fi.FullName}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..32];
        return Path.Combine(CacheFolder, hash + ".bin");
    }

    public static string CacheFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "vid-f", "analyse");

    /// <summary>Speichert das Ergebnis, damit dasselbe Video nicht zweimal untersucht wird. Fehler sind hier egal.</summary>
    public void Save(VideoInfo info)
    {
        try
        {
            Directory.CreateDirectory(CacheFolder);
            using var w = new BinaryWriter(File.Create(CachePath(info)));
            w.Write(Change.Length);
            foreach (var a in new[] { Change, Detail, Sharpness })
                w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(a.AsSpan()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static Analysis? Load(VideoInfo info, int count)
    {
        try
        {
            var path = CachePath(info);
            if (!File.Exists(path)) return null;
            using var r = new BinaryReader(File.OpenRead(path));
            if (r.ReadInt32() != count) return null;
            var a = new Analysis(count);
            foreach (var x in new[] { a.Change, a.Detail, a.Sharpness })
                r.BaseStream.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(x.AsSpan()));
            return a;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

public static unsafe class Analyzer
{
    const int SmallW = 64, SmallH = 36;

    sealed class Sample
    {
        public required int Index;
        public required byte[] Small;
        public required DecodedFrame Frame;
        public byte[]? Gray;
    }

    /// <summary>Untersucht from bis to in einem Durchlauf. Der Decoder gehört danach wieder dem Aufrufer.</summary>
    public static void Run(VideoDecoder dec, Analysis result, int from, int to, IProgress<double>? progress, CancellationToken ct)
    {
        Sample? prev = null;
        var next = dec.Get(Math.Max(0, from - 1), ct);
        int batch = next == null ? 1 : (int)Math.Clamp((200L << 20) / Math.Max(1, next.Bytes), 2, 16);
        List<DecodedFrame> ready = [];
        Task<List<DecodedFrame>>? reading = null;
        try
        {
            if (next == null) return;
            ready.Add(next);
            while (true)
            {
                reading = Task.Run(() => Read(dec, batch, to, ct), CancellationToken.None);
                var work = ready;
                var samples = new Sample[work.Count];
                Parallel.For(0, work.Count, i => samples[i] = Prepare(work[i]));
                ready = [];
                Parallel.For(0, samples.Length, i => Measure(i > 0 ? samples[i - 1] : prev, samples[i], result));
                prev?.Frame.Dispose();
                prev = samples[^1];
                for (int i = 0; i < samples.Length - 1; i++) samples[i].Frame.Dispose();
                progress?.Report(Math.Clamp((prev.Index - from + 1.0) / (to - from + 1), 0, 1));
                ready = reading.GetAwaiter().GetResult();
                reading = null;
                if (ready.Count == 0) break;
            }
            // Nicht lesbare Frames gelten als untersucht, sonst würde ewig neu gerechnet.
            for (int i = from; i <= to; i++)
                if (float.IsNaN(result.Sharpness[i])) { result.Sharpness[i] = -1; result.Change[i] = 0; result.Detail[i] = 255; }
        }
        finally
        {
            if (reading != null)
                try { ready.AddRange(reading.GetAwaiter().GetResult()); } catch (Exception) { }
            foreach (var f in ready) f.Dispose();
            prev?.Frame.Dispose();
        }
    }

    static List<DecodedFrame> Read(VideoDecoder dec, int n, int to, CancellationToken ct)
    {
        var list = new List<DecodedFrame>(n);
        try
        {
            while (list.Count < n && dec.Next(ct) is { } f)
            {
                if (f.Index > to) { f.Dispose(); break; }
                list.Add(f);
            }
            return list;
        }
        catch { foreach (var f in list) f.Dispose(); throw; }
    }

    static Sample Prepare(DecodedFrame f)
    {
        var p = f.Ptr;
        var s = new Sample { Index = f.Index, Frame = f, Small = Scale(p, SmallW, SmallH, AVPixelFormat.AV_PIX_FMT_BGR24, 3, SwsFlags.SWS_AREA) };
        if (!HasPlainLuma(p)) s.Gray = Scale(p, p->width, p->height, AVPixelFormat.AV_PIX_FMT_GRAY8, 1, SwsFlags.SWS_POINT);
        return s;
    }

    static bool HasPlainLuma(AVFrame* p)
    {
        var d = ffmpeg.av_pix_fmt_desc_get((AVPixelFormat)p->format);
        return d != null && (d->flags & (ulong)ffmpeg.AV_PIX_FMT_FLAG_RGB) == 0 && d->nb_components >= 1
            && (d->flags & (ulong)ffmpeg.AV_PIX_FMT_FLAG_PAL) == 0
            && d->comp[0].plane == 0 && d->comp[0].step == 1 && d->comp[0].depth == 8;
    }

    static byte[] Scale(AVFrame* f, int w, int h, AVPixelFormat fmt, int bpp, SwsFlags flags)
    {
        var sws = ffmpeg.sws_getContext(f->width, f->height, (AVPixelFormat)f->format, w, h, fmt, (int)flags, null, null, null);
        if (sws == null) throw new VideoException("Dieses Farbformat wird nicht unterstützt.");
        try
        {
            int stride = w * bpp;
            var buf = new byte[stride * h + 64];
            fixed (byte* d = buf)
                FF.Check(ffmpeg.sws_scale(sws, f->data.ToArray(), f->linesize.ToArray(), 0, f->height,
                    [d, null, null, null], [stride, 0, 0, 0]), "Analyse");
            return buf;
        }
        finally { ffmpeg.sws_freeContext(sws); }
    }

    static void Measure(Sample? a, Sample b, Analysis r)
    {
        var fb = b.Frame.Ptr;
        fixed (byte* gb = b.Gray)
        {
            byte* pb = b.Gray != null ? gb : fb->data[0];
            int sb = b.Gray != null ? fb->width : fb->linesize[0];
            r.Sharpness[b.Index] = Sharpness(pb, sb, fb->width, fb->height);
            if (a == null)
            {
                if (b.Index == 0) { r.Change[0] = 0; r.Detail[0] = 255; }
                return;
            }
            long sum = 0;
            for (int i = 0; i < SmallW * SmallH * 3; i++) sum += Math.Abs(a.Small[i] - b.Small[i]);
            r.Change[b.Index] = sum / (float)(SmallW * SmallH * 3);
            var fa = a.Frame.Ptr;
            if (fa->width != fb->width || fa->height != fb->height) { r.Detail[b.Index] = 255; return; }
            fixed (byte* ga = a.Gray)
                r.Detail[b.Index] = MaxBlock(a.Gray != null ? ga : fa->data[0], a.Gray != null ? fa->width : fa->linesize[0], pb, sb, fb->width, fb->height);
        }
    }

    /// <summary>Größte mittlere Abweichung in einem 8×8-Block.</summary>
    static float MaxBlock(byte* a, int sa, byte* b, int sb, int w, int h)
    {
        int cols = (w + 7) / 8, max = 0;
        var acc = stackalloc int[Math.Min(cols, 8192)];
        cols = Math.Min(cols, 8192);
        for (int y0 = 0; y0 < h; y0 += 8)
        {
            new Span<int>(acc, cols).Clear();
            int rows = Math.Min(8, h - y0);
            for (int y = y0; y < y0 + rows; y++)
            {
                byte* pa = a + (long)y * sa, pb = b + (long)y * sb;
                int c = 0;
                if (System.Runtime.Intrinsics.X86.Sse2.IsSupported)
                    for (; c + 1 < cols && c * 8 + 16 <= w; c += 2)
                    {
                        var s = System.Runtime.Intrinsics.X86.Sse2.SumAbsoluteDifferences(
                            System.Runtime.Intrinsics.X86.Sse2.LoadVector128(pa + c * 8),
                            System.Runtime.Intrinsics.X86.Sse2.LoadVector128(pb + c * 8));
                        acc[c] += System.Runtime.Intrinsics.Vector128.GetElement(s, 0);
                        acc[c + 1] += System.Runtime.Intrinsics.Vector128.GetElement(s, 4);
                    }
                for (; c < cols; c++)
                    for (int x = c * 8; x < Math.Min(w, c * 8 + 8); x++) acc[c] += Math.Abs(pa[x] - pb[x]);
            }
            for (int c = 0; c < cols; c++) if (acc[c] > max) max = acc[c];
        }
        return max / 64f;
    }

    static float Sharpness(byte* p, int stride, int w, int h)
    {
        if (w < 3 || h < 3) return 0;
        long n = 0; double sum = 0, sq = 0;
        int vn = Vector<byte>.Count;
        for (int y = 1; y < h - 1; y += 2)
        {
            byte* m = p + (long)y * stride, u = m - stride, d = m + stride;
            int x = 1; long rs = 0, rq = 0;
            var vs = Vector<int>.Zero; var vq = Vector<int>.Zero;
            for (; x + vn <= w - 1; x += vn)
            {
                Vector.Widen(Vector.Load(m + x), out var m0, out var m1);
                Vector.Widen(Vector.Load(m + x - 1), out var l0, out var l1);
                Vector.Widen(Vector.Load(m + x + 1), out var r0, out var r1);
                Vector.Widen(Vector.Load(u + x), out var u0, out var u1);
                Vector.Widen(Vector.Load(d + x), out var d0, out var d1);
                Add(Vector.AsVectorInt16(l0 + r0 + u0 + d0 - m0 * 4), ref vs, ref vq);
                Add(Vector.AsVectorInt16(l1 + r1 + u1 + d1 - m1 * 4), ref vs, ref vq);
                if ((x / vn & 63) == 63) { rq += Sum(vq); vq = Vector<int>.Zero; }
            }
            rs += Vector.Sum(vs); rq += Sum(vq);
            for (; x < w - 1; x++) { int v = m[x - 1] + m[x + 1] + u[x] + d[x] - 4 * m[x]; rs += v; rq += v * v; }
            sum += rs; sq += rq; n += w - 2;
        }
        double mean = sum / n;
        return (float)(sq / n - mean * mean);

        static void Add(Vector<short> v, ref Vector<int> s, ref Vector<int> q)
        {
            Vector.Widen(v, out var a, out var b);
            s += a + b;
            q += a * a + b * b;
        }
        static long Sum(Vector<int> v) { long t = 0; for (int i = 0; i < Vector<int>.Count; i++) t += v[i]; return t; }
    }
}
