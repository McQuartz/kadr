using System.Collections.Concurrent;
using System.Diagnostics;
using VidF.Core;

namespace VidF.Tests;

/// <summary>
/// Testvideos, in denen jeder Frame seine eigene Nummer als Muster aus 12 hellen und dunklen Feldern trägt.
/// So lässt sich am Bild selbst prüfen, ob wirklich der richtige Frame kam.
/// </summary>
public static class Clips
{
    public const int W = 384, H = 216;
    static readonly string Dir = Directory.CreateTempSubdirectory("vidf-tests-").FullName;
    static readonly ConcurrentDictionary<string, Lazy<string>> Made = [];
    static readonly string Tool = Environment.GetEnvironmentVariable("VIDF_TEST_FFMPEG") ?? "ffmpeg";

    public static string Get(string file, int frames, string args, Func<int, int>? number = null, string input = "-r 30") =>
        Made.GetOrAdd(file, _ => new(() =>
        {
            var path = Path.Combine(Dir, file);
            var psi = new ProcessStartInfo(Tool, $"-hide_banner -loglevel error -y -f rawvideo -pix_fmt gray -s {W}x{H} {input} -i pipe:0 {args} \"{path}\"")
            { RedirectStandardInput = true, RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync();
            using (var s = p.StandardInput.BaseStream)
                for (int i = 0; i < frames; i++) s.Write(Draw(number?.Invoke(i) ?? i));
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, err.Result);
            return path;
        })).Value;

    public static void Tools(string args)
    {
        using var p = Process.Start(new ProcessStartInfo(Tool, "-hide_banner -loglevel error -y " + args) { RedirectStandardError = true })!;
        var e = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, e);
    }

    public static string Temp(string name) => Path.Combine(Dir, name);

    static byte[] Draw(int n)
    {
        var px = new byte[W * H];
        Array.Fill(px, (byte)110);
        for (int bit = 0; bit < 12; bit++)
        {
            byte v = (n >> bit & 1) == 1 ? (byte)220 : (byte)30;
            int cx = bit % 4 * 96, cy = bit / 4 * 72;
            for (int y = cy + 8; y < cy + 64; y++) px.AsSpan(y * W + cx + 8, 80).Fill(v);
        }
        return px;
    }

    /// <summary>Liest die Nummer aus einem Bild zurück. Größe und Zuschnitt dürfen abweichen, solange das ganze Muster drauf ist.</summary>
    public static int Read(PixelImage img)
    {
        int n = 0;
        for (int bit = 0; bit < 12; bit++)
        {
            int x = (int)((bit % 4 * 96 + 48) / (double)W * img.Width), y = (int)((bit / 4 * 72 + 36) / (double)H * img.Height);
            if (img.Data[y * img.Stride + x * 4 + 1] > 125) n |= 1 << bit;
        }
        return n;
    }
}
