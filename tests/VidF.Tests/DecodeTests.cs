using VidF.Core;

namespace VidF.Tests;

public class DecodeTests
{
    public static TheoryData<string, string> Formats => new()
    {
        { "h264.mp4", "-c:v libx264 -bf 3 -g 60 -pix_fmt yuv420p" },
        { "h264-opengop.mkv", "-c:v libx264 -bf 3 -g 40 -x264-params open-gop=1 -pix_fmt yuv420p" },
        { "h264.ts", "-c:v libx264 -bf 2 -g 50 -pix_fmt yuv420p" },
        { "h264.avi", "-c:v libx264 -bf 2 -g 50 -pix_fmt yuv420p" },
        { "h264.flv", "-c:v libx264 -bf 2 -g 50 -pix_fmt yuv420p" },
        { "roh.h264", "-c:v libx264 -bf 0 -g 50 -pix_fmt yuv420p" },
        { "roh-b.h264", "-c:v libx264 -bf 3 -g 50 -pix_fmt yuv420p" },
        { "hevc.mov", "-c:v libx265 -x265-params log-level=none:keyint=60:open-gop=1 -tag:v hvc1 -pix_fmt yuv420p10le" },
        { "vp9.webm", "-c:v libvpx-vp9 -g 60 -deadline realtime -cpu-used 8 -pix_fmt yuv420p" },
        { "vp8.webm", "-c:v libvpx -g 60 -deadline realtime -auto-alt-ref 1 -lag-in-frames 10 -b:v 2M -pix_fmt yuv420p" },
        { "mpeg4.avi", "-c:v mpeg4 -bf 2 -g 50 -q:v 2 -pix_fmt yuv420p" },
        { "mpeg2.mpg", "-c:v mpeg2video -bf 2 -g 15 -q:v 2 -pix_fmt yuv420p" },
        { "mjpeg.mov", "-c:v mjpeg -q:v 2 -pix_fmt yuvj420p" },
        { "wmv.wmv", "-c:v wmv2 -g 50 -q:v 2 -pix_fmt yuv420p" },
        { "anim.gif", "" },
        { "prores.mov", "-c:v prores_ks -pix_fmt yuv422p10le" },
    };

    static int Show(VideoDecoder d, Converter c, int frame)
    {
        using var f = d.Get(frame);
        Assert.NotNull(f);
        Assert.Equal(frame, f.Index);
        return Clips.Read(c.Convert(f));
    }

    [Theory, MemberData(nameof(Formats))]
    public void Every_format_hits_the_exact_frame(string file, string args)
    {
        const int n = 200;
        using var d = VideoDecoder.Open(Clips.Get(file, n, args));
        using var c = new Converter(d.Info);
        Assert.Equal(n, d.Index.Count);
        for (int i = 0; i < n; i++) Assert.Equal(i, Show(d, c, i));
        var rnd = new Random(7);
        for (int k = 0; k < 40; k++) { int i = rnd.Next(n); Assert.Equal(i, Show(d, c, i)); }
        for (int i = n - 1; i > n - 12; i--) Assert.Equal(i, Show(d, c, i));
    }

    [Fact]
    public void Variable_frame_rate_uses_real_timestamps()
    {
        // Erst 60, dann 15 Bilder pro Sekunde: "Zeit mal fps" läge hier daneben.
        var path = Clips.Get("vfr.mp4", 200, "-vf \"setpts='if(lt(N,100),N/60,100/60+(N-100)/15)/TB'\" -fps_mode vfr -enc_time_base 1:90000 -c:v libx264 -bf 2 -pix_fmt yuv420p");
        using var d = VideoDecoder.Open(path);
        using var c = new Converter(d.Info);
        Assert.Equal(200, d.Index.Count);
        Assert.True(d.Index.IsVariable);
        Assert.Equal(100 / 60.0, d.Index.Time(100), 2);
        Assert.Equal(130, d.Index.AtTime(100 / 60.0 + 30.5 / 15));
        foreach (int i in new[] { 150, 99, 100, 101, 3, 199 }) Assert.Equal(i, Show(d, c, i));
    }

    [Fact]
    public void Trimmed_start_drops_hidden_frames()
    {
        var src = Clips.Get("h264.mp4", 200, "-c:v libx264 -bf 3 -g 60 -pix_fmt yuv420p");
        var cut = Clips.Temp("geschnitten.mp4");
        Clips.Tools($"-ss 1 -i \"{src}\" -c copy \"{cut}\"");
        using var d = VideoDecoder.Open(cut);
        using var c = new Converter(d.Info);
        int first = Show(d, c, 0);
        Assert.InRange(first, 28, 31);
        foreach (int i in new[] { 80, 5, 0, d.Index.Count - 1 }) Assert.Equal(first + i, Show(d, c, i));
    }

    [Theory, InlineData(90), InlineData(180), InlineData(270)]
    public void Phone_rotation_is_applied(int degrees)
    {
        var src = Clips.Get("h264.mp4", 200, "-c:v libx264 -bf 3 -g 60 -pix_fmt yuv420p");
        var rot = Clips.Temp($"gedreht{degrees}.mp4");
        Clips.Tools($"-display_rotation {degrees} -i \"{src}\" -c copy \"{rot}\"");
        using var d = VideoDecoder.Open(rot);
        using var c = new Converter(d.Info);
        Assert.Equal(degrees == 180 ? Clips.W : Clips.H, d.Info.Width);
        using var f = d.Get(77);
        var img = c.Convert(f!);
        Assert.Equal(d.Info.Width, img.Width);
        // -display_rotation dreht gegen den Uhrzeigersinn: im selben Maß im Uhrzeigersinn zurückgedreht ist es wieder lesbar.
        Assert.Equal(77, Clips.Read(img.Rotate(degrees)));
    }

    [Fact]
    public void Truncated_file_stays_usable()
    {
        var src = Clips.Get("h264.ts", 200, "-c:v libx264 -bf 2 -g 50 -pix_fmt yuv420p");
        var bytes = File.ReadAllBytes(src);
        var half = Clips.Temp("halb.ts");
        File.WriteAllBytes(half, bytes[..(bytes.Length * 6 / 10)]);
        using var d = VideoDecoder.Open(half);
        using var c = new Converter(d.Info);
        Assert.InRange(d.Index.Count, 50, 190);
        Assert.Equal(40, Show(d, c, 40));
    }

    [Fact]
    public void Garbage_gives_a_readable_error()
    {
        var p = Clips.Temp("kaputt.mp4");
        File.WriteAllBytes(p, Enumerable.Range(0, 50000).Select(i => (byte)(i * 31)).ToArray());
        Assert.Throws<VideoException>(() => VideoDecoder.Open(p));
        File.WriteAllBytes(p, []);
        Assert.Throws<VideoException>(() => VideoDecoder.Open(p));
        Assert.Throws<VideoException>(() => VideoDecoder.Open(Clips.Temp("gibtsnicht.mp4")));
        var wav = Clips.Temp("nurton.wav");
        Clips.Tools($"-f lavfi -i sine=d=1 \"{wav}\"");
        Assert.Throws<VideoException>(() => VideoDecoder.Open(wav));
    }

    [Fact]
    public void Damaged_middle_does_not_crash()
    {
        var bytes = File.ReadAllBytes(Clips.Get("h264.ts", 200, "-c:v libx264 -bf 2 -g 50 -pix_fmt yuv420p"));
        var rnd = new Random(3);
        for (int i = bytes.Length / 3; i < bytes.Length / 2; i += 40) bytes[i] = (byte)rnd.Next(256);
        var p = Clips.Temp("beschaedigt.ts");
        File.WriteAllBytes(p, bytes);
        using var d = VideoDecoder.Open(p);
        for (int i = 0; i < d.Index.Count; i += 7) d.Get(i)?.Dispose();
    }

    [Fact]
    public void Hdr_is_converted_to_normal_brightness()
    {
        var p = Clips.Temp("hdr.mp4");
        Clips.Tools($"-f lavfi -i color=c=gray:s=320x180:r=30:d=0.2 -pix_fmt yuv420p10le -c:v libx265 -x265-params log-level=none:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc -color_primaries bt2020 -color_trc smpte2084 -colorspace bt2020nc \"{p}\"");
        using var d = VideoDecoder.Open(p);
        Assert.True(d.Info.IsHdr);
        using var c = new Converter(d.Info);
        using var f = d.Get(0);
        var img = c.Convert(f!);
        // PQ-Code 50 % sind rund 92 cd/m², also ein eher helles Bild und kein Mittelgrau.
        Assert.InRange(img.Data[(90 * 320 + 160) * 4 + 1], 140, 255);
    }
}
