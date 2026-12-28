using SkiaSharp;
using VidF.Core;

namespace VidF.Tests;

public class ExportTests
{
    static string Clip => Clips.Get("lang.mp4", 1200, "-c:v libx264 -bf 3 -g 120 -pix_fmt yuv420p");
    static string Folder() => Directory.CreateTempSubdirectory("vidf-export-").FullName;

    static PixelImage Load(string path)
    {
        using var b = SKBitmap.Decode(path);
        using var c = b.Copy(SKColorType.Bgra8888);
        var img = new PixelImage(c.Width, c.Height);
        c.Bytes.CopyTo(img.Data, 0);
        return img;
    }

    [Theory, InlineData(ExportFormat.Png, "png"), InlineData(ExportFormat.Jpg, "jpg")]
    public async Task Images_contain_the_right_frames(ExportFormat format, string ext)
    {
        using var d = VideoDecoder.Open(Clip);
        int[] frames = [0, 7, 119, 120, 500, 501, 502, 1199];
        var dir = Folder();
        var r = await Exporter.RunAsync(d, new() { Frames = frames, Folder = dir, Format = format }, null, default);
        Assert.Equal(frames.Length, r.Written);
        Assert.Equal(0, r.Skipped);
        foreach (int f in frames) Assert.Equal(f, Clips.Read(Load(Path.Combine(dir, $"lang_{f + 1:D4}.{ext}"))));
    }

    [Fact]
    public async Task Crop_and_resize()
    {
        using var d = VideoDecoder.Open(Clip);
        var dir = Folder();
        var r = await Exporter.RunAsync(d, new() { Frames = [1], Folder = dir, Crop = new(0, 0, 96, 72), Width = 48 }, null, default);
        var img = Load(r.FirstFile);
        Assert.Equal((48, 36), (img.Width, img.Height));
        Assert.True(img.Data[(18 * 48 + 24) * 4] > 200);
    }

    [Fact]
    public async Task Never_overwrites()
    {
        using var d = VideoDecoder.Open(Clip);
        var dir = Folder();
        for (int i = 0; i < 2; i++) await Exporter.RunAsync(d, new() { Frames = [3, 4, 5], Folder = dir, Pattern = "bild" }, null, default);
        Assert.Equal(6, Directory.GetFiles(dir).Length);
    }

    [Fact]
    public async Task Cancel_stops_quickly()
    {
        using var d = VideoDecoder.Open(Clip);
        using var cts = new CancellationTokenSource(150);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Exporter.RunAsync(d, new() { Frames = [.. Enumerable.Range(0, 1200)], Folder = Folder() }, null, cts.Token));
    }

    [Fact]
    public async Task Clip_keeps_range_and_speed()
    {
        using var d = VideoDecoder.Open(Clip);
        var r = await Exporter.RunAsync(d, new() { Frames = [.. Enumerable.Range(130, 60)], Folder = Folder(), Format = ExportFormat.Mp4 }, null, default);
        using var v = VideoDecoder.Open(r.FirstFile);
        using var c = new Converter(v.Info);
        Assert.Equal(60, v.Index.Count);
        Assert.Equal(2.0, v.Index.Duration, 2);
        foreach (int i in new[] { 0, 20, 59 }) { using var f = v.Get(i); Assert.Equal(130 + i, Clips.Read(c.Convert(f!))); }
    }

    [Fact]
    public async Task Gif_plays_at_chosen_rate_and_size()
    {
        using var d = VideoDecoder.Open(Clip);
        var r = await Exporter.RunAsync(d, new() { Frames = [.. Enumerable.Range(300, 60)], Folder = Folder(), Format = ExportFormat.Gif, Fps = 10, Width = 192 }, null, default);
        using var v = VideoDecoder.Open(r.FirstFile);
        using var c = new Converter(v.Info);
        Assert.Equal(20, v.Index.Count);
        Assert.Equal(192, v.Info.Width);
        using var f = v.Get(10);
        Assert.Equal(330, Clips.Read(c.Convert(f!)));
    }

    [Fact]
    public async Task Clip_with_sound_and_odd_size()
    {
        var p = Clips.Temp("ton.mp4");
        Clips.Tools($"-f lavfi -i testsrc2=s=322x182:r=30:d=3 -f lavfi -i sine=d=3 -pix_fmt yuv420p -c:v libx264 -c:a aac \"{p}\"");
        using var d = VideoDecoder.Open(p);
        var r = await Exporter.RunAsync(d, new() { Frames = [.. Enumerable.Range(30, 30)], Folder = Folder(), Format = ExportFormat.Mp4, Crop = new(0, 0, 201, 101) }, null, default);
        using var v = VideoDecoder.Open(r.FirstFile);
        Assert.True(v.Info.HasAudio);
        Assert.Equal((200, 100), (v.Info.Width, v.Info.Height));
        Assert.Equal(30, v.Index.Count);
    }

    [Theory]
    [InlineData("{video}_{frame}_{zeit}", "Mein Clip_000043_00-01-02-500")]
    [InlineData("a/b:c?{nr}", "a_b_c_0009")]
    [InlineData("", "Mein Clip_000043")]
    [InlineData("con", "_con")]
    [InlineData("...", "frame")]
    public void Names(string pattern, string expected) =>
        Assert.Equal(expected, NamePattern.Build(pattern, Path.Combine("x", "Mein Clip.mp4"), 42, 216000, 62.5, 9));
}
