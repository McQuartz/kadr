using VidF.Core;

namespace VidF.Tests;

public class ServerTests
{
    const string Args = "-c:v libx264 -bf 3 -g 120 -pix_fmt yuv420p";
    static string Clip => Clips.Get("lang.mp4", 1200, Args);

    static void Until(Func<bool> done, int ms = 15000)
    {
        var end = Environment.TickCount64 + ms;
        while (!done()) { Assert.True(Environment.TickCount64 < end, "Zeit abgelaufen"); Thread.Sleep(5); }
    }

    [Theory, InlineData(300_000), InlineData(20_000_000), InlineData(500_000_000)]
    public void Preview_is_exact_and_memory_stays_bounded(long budget)
    {
        FrameReady? last = null; string? failed = null; long peak = 0;
        using var s = new FrameServer(VideoDecoder.Open(Clip), budget);
        s.Ready += r => { if (!r.Approximate) last = r; peak = Math.Max(peak, s.CacheBytes); };
        s.Failed += m => failed = m;
        void Check(int i)
        {
            s.Request(i);
            Until(() => last?.Frame == i || failed != null);
            Assert.Null(failed);
            Assert.Equal(i, last!.Actual);
            Assert.Equal(i, Clips.Read(last.Image));
        }
        foreach (int i in new[] { 0, 1, 2, 700, 1199, 5 }) Check(i);
        for (int i = 640; i > 560; i--) Check(i);
        for (int i = 300; i < 360; i++) Check(i);
        Thread.Sleep(200);
        Assert.True(s.CacheBytes <= Math.Max(budget, 400_000), $"{s.CacheBytes}");
    }

    [Fact]
    public void Wild_scrubbing_ends_on_the_last_request()
    {
        FrameReady? last = null;
        using var s = new FrameServer(VideoDecoder.Open(Clip), 100_000_000);
        s.Ready += r => { if (!r.Approximate) last = r; };
        var rnd = new Random(1);
        for (int k = 0; k < 400; k++) { s.Request(rnd.Next(1200)); if (k % 9 == 0) Thread.Sleep(3); }
        s.Request(847);
        Until(() => last?.Frame == 847);
        Assert.Equal(847, Clips.Read(last!.Image));
    }

    [Fact]
    public void Thumbnails_are_exact_and_replaceable()
    {
        using var t = new ThumbServer(VideoDecoder.Open(Clip), 2_000_000);
        t.Want(Enumerable.Range(0, 1200));
        Thread.Sleep(30);
        int[] want = [1100, 14, 15, 16, 600, 120];
        t.Want(want);
        Until(() => want.All(f => t.TryGet(f) != null));
        foreach (int f in want) Assert.Equal(f, Clips.Read(t.TryGet(f)!));
        Assert.True(t.Bytes <= 2_000_000);
    }

    [Fact]
    public void Analysis_finds_cuts_and_duplicates()
    {
        // Jede Nummer steht dreimal hintereinander, wie bei einer Bildschirmaufnahme.
        var path = Clips.Get("doppelt.mp4", 90, "-c:v libx264 -crf 18 -g 30 -pix_fmt yuv420p", i => i / 3);
        using var d = VideoDecoder.Open(path);
        var a = new Analysis(d.Index.Count);
        Analyzer.Run(d, a, 0, 89, null, default);
        Assert.True(a.IsComplete(0, 89));
        var dup = a.Duplicates();
        for (int i = 0; i < 90; i++) Assert.True(dup[i] == (i % 3 != 0), $"Frame {i}: {a.Detail[i]}");

        var scenes = Clips.Temp("szenen.mp4");
        Clips.Tools($"-f lavfi -i testsrc2=s=320x180:r=30:d=2 -f lavfi -i mandelbrot=s=320x180:r=30 -f lavfi -i smptebars=s=320x180:r=30:d=2 -filter_complex \"[1]trim=duration=2,format=yuv420p,setsar=1[m];[0]format=yuv420p,setsar=1[a];[2]format=yuv420p,setsar=1[b];[a][m][b]concat=n=3\" -c:v libx264 \"{scenes}\"");
        using var s = VideoDecoder.Open(scenes);
        var r = new Analysis(s.Index.Count);
        Analyzer.Run(s, r, 0, s.Index.Count - 1, null, default);
        Assert.Equal([60, 120], r.Cuts());
    }

    [Fact]
    public void Sharpest_frame_wins()
    {
        var p = Clips.Temp("unscharf.mp4");
        Clips.Tools($"-f lavfi -i testsrc2=s=640x360:r=30:d=2 -vf \"boxblur=8:enable='not(eq(n,37))'\" -c:v libx264 -crf 12 \"{p}\"");
        using var d = VideoDecoder.Open(p);
        var a = new Analysis(60);
        Analyzer.Run(d, a, 20, 50, null, default);
        Assert.Equal(37, a.Sharpest(20, 50));
        Assert.True(float.IsNaN(a.Sharpness[10]));
    }

    [Fact]
    public void Analysis_is_remembered()
    {
        Analysis.CacheFolder = Clips.Temp("cache");
        using var d = VideoDecoder.Open(Clip);
        Assert.Null(Analysis.Load(d.Info, 1200));
        var a = new Analysis(1200);
        a.Sharpness[5] = 42;
        a.Save(d.Info);
        Assert.Equal(42, Analysis.Load(d.Info, 1200)!.Sharpness[5]);
        Assert.Null(Analysis.Load(d.Info, 1199));
    }
}
