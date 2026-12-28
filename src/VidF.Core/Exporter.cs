using System.Diagnostics;
using System.Globalization;
using SkiaSharp;

namespace VidF.Core;

public enum ExportFormat { Png, Jpg, Gif, Mp4 }

public sealed record ExportOptions
{
    /// <summary>Aufsteigend sortierte Frames.</summary>
    public required IReadOnlyList<int> Frames { get; init; }
    public required string Folder { get; init; }
    public string Pattern { get; init; } = NamePattern.Default;
    public ExportFormat Format { get; init; } = ExportFormat.Png;
    public int JpgQuality { get; init; } = 92;
    public CropRect? Crop { get; init; }
    /// <summary>0 heißt Originalgröße.</summary>
    public int Width { get; init; }
    /// <summary>Bildrate für GIF und Clip. 0 heißt wie im Video.</summary>
    public double Fps { get; init; }
    public bool Audio { get; init; } = true;
}

public sealed record ExportResult(int Written, int Skipped, string FirstFile);

/// <summary>Dateinamen aus Bausteinen: {video} {frame} {zeit} {nr}</summary>
public static class NamePattern
{
    public const string Default = "{video}_{frame}";

    public static string Build(string pattern, string videoPath, int frame, int count, double seconds, int number)
    {
        var t = TimeSpan.FromMilliseconds(Math.Round(seconds * 1000));
        int digits = Math.Max(4, count.ToString(CultureInfo.InvariantCulture).Length);
        var name = (string.IsNullOrWhiteSpace(pattern) ? Default : pattern)
            .Replace("{video}", Path.GetFileNameWithoutExtension(videoPath), StringComparison.OrdinalIgnoreCase)
            .Replace("{frame}", (frame + 1).ToString("D" + digits, CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{zeit}", $"{(int)t.TotalHours:D2}-{t.Minutes:D2}-{t.Seconds:D2}-{t.Milliseconds:D3}", StringComparison.OrdinalIgnoreCase)
            .Replace("{nr}", number.ToString("D4", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
        // Windows-Regeln gelten immer, auch wenn unter Linux getestet wird.
        var safe = new string(name.Select(c => c < 32 || "<>:\"/\\|?*".Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        if (safe.Length > 180) safe = safe[..180];
        var stem = safe.Split('.')[0].ToUpperInvariant();
        bool reserved = stem is "CON" or "PRN" or "AUX" or "NUL"
            || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]);
        return safe.Length == 0 ? "frame" : reserved ? "_" + safe : safe;
    }
}

public static class Exporter
{
    static readonly Lock NameGate = new();

    public static (int W, int H) OutputSize(VideoInfo info, ExportOptions o)
    {
        var c = (o.Crop ?? new CropRect(0, 0, info.Width, info.Height)).Clamp(info.Width, info.Height);
        if (o.Width <= 0 || o.Width == c.Width) return (c.Width, c.Height);
        return (o.Width, Math.Max(1, (int)Math.Round((double)c.Height * o.Width / c.Width)));
    }

    public static PixelImage Shape(PixelImage img, VideoInfo info, ExportOptions o)
    {
        if (o.Crop is { } c) img = img.Crop(c);
        var (w, h) = OutputSize(info, o);
        return w == img.Width && h == img.Height ? img : Resize(img, w, h);
    }

    public static unsafe PixelImage Resize(PixelImage img, int w, int h)
    {
        var dst = new PixelImage(w, h);
        fixed (byte* s = img.Data)
        fixed (byte* d = dst.Data)
        {
            using var a = new SKPixmap(Info(img), (nint)s, img.Stride);
            using var b = new SKPixmap(Info(dst), (nint)d, dst.Stride);
            var how = w < img.Width ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear) : new SKSamplingOptions(SKCubicResampler.Mitchell);
            if (!a.ScalePixels(b, how)) throw new VideoException("Die Größe lässt sich nicht ändern.");
        }
        return dst;
    }

    static SKImageInfo Info(PixelImage i) => new(i.Width, i.Height, SKColorType.Bgra8888, SKAlphaType.Opaque, SKColorSpace.CreateSrgb());

    public static unsafe byte[] Encode(PixelImage img, ExportFormat format, int quality)
    {
        fixed (byte* p = img.Data)
        {
            using var map = new SKPixmap(Info(img), (nint)p, img.Stride);
            using var data = format == ExportFormat.Png
                ? map.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.Sub | SKPngEncoderFilterFlags.Up, 4))
                : map.Encode(new SKJpegEncoderOptions(quality, SKJpegEncoderDownsample.Downsample444, SKJpegEncoderAlphaOption.Ignore));
            return data?.ToArray() ?? throw new VideoException("Das Bild ist für dieses Format zu groß.");
        }
    }

    public static Task<ExportResult> RunAsync(VideoDecoder source, ExportOptions o, IProgress<double>? progress, CancellationToken ct) =>
        Task.Run(() =>
        {
            if (o.Frames.Count == 0) throw new VideoException("Es ist nichts zum Exportieren ausgewählt.");
            Directory.CreateDirectory(o.Folder);
            return o.Format is ExportFormat.Png or ExportFormat.Jpg ? Images(source, o, progress, ct) : Movie(source, o, progress, ct);
        }, ct);

    static ExportResult Images(VideoDecoder source, ExportOptions o, IProgress<double>? progress, CancellationToken ct)
    {
        int workers = Math.Clamp(Environment.ProcessorCount - 1, 1, 8);
        // Bei 4K und mehr belegt jedes Bild viel Speicher, dann weniger gleichzeitig.
        long perImage = (long)source.Info.Width * source.Info.Height * 12;
        workers = (int)Math.Clamp(Math.Min(workers, (768L << 20) / Math.Max(1, perImage)), 1, 8);
        using var dec = source.Fork(0);
        using var slots = new SemaphoreSlim(workers);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var converters = new System.Collections.Concurrent.ConcurrentBag<Converter>();
        var tasks = new List<Task>();
        Exception? error = null;
        string first = "";
        int written = 0, skipped = 0;
        var info = source.Info;
        try
        {
            for (int n = 0; n < o.Frames.Count; n++)
            {
                cts.Token.ThrowIfCancellationRequested();
                int frame = o.Frames[n], number = n + 1;
                var f = dec.Get(frame, cts.Token);
                if (f == null || f.Index != frame) { f?.Dispose(); skipped++; continue; }
                slots.Wait(cts.Token);
                tasks.RemoveAll(t => t.IsCompleted);
                var work = new Task(() =>
                {
                    try
                    {
                        using (f)
                        {
                            if (!converters.TryTake(out var conv)) conv = new Converter(info);
                            byte[] bytes;
                            try { bytes = Encode(Shape(conv.Convert(f), info, o), o.Format, o.JpgQuality); }
                            finally { converters.Add(conv); }
                            if (number == 1) CheckSpace(o.Folder, bytes.LongLength * o.Frames.Count);
                            var name = NamePattern.Build(o.Pattern, info.Path, frame, source.Index.Count, source.Index.Time(frame), number);
                            var path = Write(o.Folder, name, o.Format == ExportFormat.Png ? ".png" : ".jpg", bytes);
                            if (Interlocked.Increment(ref written) == 1 || number == 1) first = path;
                            progress?.Report((written + skipped) / (double)o.Frames.Count);
                        }
                    }
                    catch (Exception e) { Interlocked.CompareExchange(ref error, e, null); cts.Cancel(); }
                    finally { slots.Release(); }
                });
                tasks.Add(work);
                // Das erste Bild allein: so fällt fehlender Platz auf, bevor tausend Dateien entstehen.
                if (n == 0) work.RunSynchronously(); else work.Start();
            }
        }
        catch (OperationCanceledException) when (error != null) { }
        finally
        {
            Task.WaitAll([.. tasks]);
            foreach (var c in converters) c.Dispose();
        }
        if (error != null) throw Friendly(error);
        return new ExportResult(written, skipped, first);
    }

    static Exception Friendly(Exception e) => e switch
    {
        VideoException => e,
        UnauthorizedAccessException => new VideoException("In diesen Ordner darf nicht geschrieben werden. Wähl bitte einen anderen."),
        IOException => new VideoException("Schreiben fehlgeschlagen: " + e.Message),
        _ => e,
    };

    static void CheckSpace(string folder, long needed)
    {
        long free;
        try { free = new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return; }
        if (needed > free - (200L << 20))
            throw new VideoException($"Zu wenig Speicherplatz: Der Export braucht etwa {Size(needed)}, frei sind {Size(free)}.");
    }

    public static string Size(long bytes)
    {
        var de = CultureInfo.GetCultureInfo("de-DE");
        return bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.0", de) + " GB"
            : bytes >= 1L << 20 ? (bytes / (double)(1L << 20)).ToString("0.0", de) + " MB"
            : Math.Max(1, bytes >> 10) + " KB";
    }

    /// <summary>Überschreibt nie: Gibt es den Namen schon, kommt eine Zahl dahinter.</summary>
    static string Write(string folder, string name, string ext, byte[] bytes)
    {
        for (int i = 1; ; i++)
        {
            var path = Path.Combine(folder, i == 1 ? name + ext : $"{name} ({i}){ext}");
            FileStream fs;
            try { fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write); }
            catch (IOException) when (File.Exists(path)) { continue; }
            try { using (fs) fs.Write(bytes); }
            catch { try { File.Delete(path); } catch (IOException) { } throw; }
            return path;
        }
    }

    static ExportResult Movie(VideoDecoder source, ExportOptions o, IProgress<double>? progress, CancellationToken ct)
    {
        var info = source.Info; var index = source.Index; var frames = o.Frames;
        bool gif = o.Format == ExportFormat.Gif;
        double fps = o.Fps > 0 ? o.Fps : Math.Clamp(index.AverageFps, 1, 240);
        if (gif) fps = Math.Min(fps, 50);
        var (w, h) = OutputSize(info, o);
        if (!gif)
        {
            // Der H.264-Encoder kann höchstens 4096×2304, dreht sich das Bild, auch umgekehrt.
            double s = Math.Min(1, Math.Min(4096.0 / Math.Max(w, h), 2304.0 / Math.Min(w, h)));
            w = Math.Max(16, (int)(w * s)) & ~1; h = Math.Max(16, (int)(h * s)) & ~1;
        }
        // Lückenlose Bereiche behalten ihr Tempo. Ausgedünnte Listen zeigen jeden Frame gleich lang.
        bool solid = frames[^1] - frames[0] == frames.Count - 1;
        double start = index.Time(frames[0]), length = index.Time(frames[^1]) + index.FrameDuration(frames[^1]) - start;
        int ticks = Math.Max(1, (int)Math.Round(length * fps));
        bool audio = !gif && o.Audio && info.HasAudio && solid;
        var name = NamePattern.Build(o.Pattern, info.Path, frames[0], index.Count, start, 1);
        string ext = gif ? ".gif" : ".mp4", path;
        lock (NameGate)
        {
            int i = 1;
            do path = Path.Combine(o.Folder, i == 1 ? name + ext : $"{name} ({i}){ext}"); while (File.Exists(path) && ++i > 0);
        }
        var inv = CultureInfo.InvariantCulture;
        var psi = new ProcessStartInfo(FF.FfmpegExe) { RedirectStandardInput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        if (!OperatingSystem.IsWindows()) psi.Environment["LD_LIBRARY_PATH"] = FF.LibraryPath;
        void A(params string[] a) { foreach (var x in a) psi.ArgumentList.Add(x); }
        A("-hide_banner", "-loglevel", "error", "-n", "-f", "rawvideo", "-pix_fmt", "bgr0", "-s", $"{w}x{h}", "-r", fps.ToString("0.######", inv), "-i", "pipe:0");
        if (audio) A("-ss", start.ToString("0.######", inv), "-t", length.ToString("0.######", inv), "-i", info.Path);
        A("-map", "0:v");
        if (gif) A("-filter_complex", "[0:v]split[a][b];[a]palettegen=stats_mode=single:reserve_transparent=0[p];[b][p]paletteuse=new=1:dither=sierra2_4a", "-loop", "0");
        else
        {
            long rate = (long)Math.Clamp(w * (double)h * Math.Min(fps, 60) * 0.14, 1_000_000, 80_000_000);
            A("-vf", "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p", "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709",
                "-c:v", "libopenh264", "-b:v", rate.ToString(inv), "-allow_skip_frames", "0", "-movflags", "+faststart");
            if (audio) A("-map", "1:a:0", "-c:a", "aac", "-b:a", "192k");
        }
        // Bei -filter_complex entfällt das direkte Mapping des Eingangs.
        if (gif) { int i = psi.ArgumentList.IndexOf("-map"); psi.ArgumentList.RemoveAt(i); psi.ArgumentList.RemoveAt(i); }
        A(path);

        using var proc = Process.Start(psi) ?? throw new VideoException("Der Encoder startet nicht.");
        var errors = proc.StandardError.ReadToEndAsync(CancellationToken.None);
        bool ok = false; int skipped = 0;
        try
        {
            using var dec = source.Fork(0);
            using var conv = new Converter(info);
            using var pipe = proc.StandardInput.BaseStream;
            int have = -1; byte[]? last = null;
            int total = solid ? ticks : frames.Count;
            for (int k = 0; k < total; k++)
            {
                ct.ThrowIfCancellationRequested();
                int frame = solid ? Math.Min(frames[^1], index.AtTime(start + (k + 0.001) / fps)) : frames[k];
                if (frame != have || last == null)
                {
                    using var f = dec.Get(frame, ct);
                    if (f == null || f.Index != frame) skipped++;
                    if (f != null)
                    {
                        var img = Shape(conv.Convert(f), info, o);
                        last = (img.Width == w && img.Height == h ? img : Resize(img, w, h)).Data;
                    }
                    have = frame;
                }
                if (last == null) continue;
                pipe.Write(last);
                progress?.Report((k + 1.0) / total);
            }
            pipe.Close();
            while (!proc.WaitForExit(100)) ct.ThrowIfCancellationRequested();
            if (proc.ExitCode != 0) throw new VideoException("Export fehlgeschlagen: " + LastLine(errors.Result));
            ok = true;
            return new ExportResult(1, skipped, path);
        }
        catch (IOException)
        {
            proc.WaitForExit(2000);
            throw new VideoException("Export fehlgeschlagen: " + LastLine(errors.Result));
        }
        finally
        {
            if (!ok)
            {
                try { if (!proc.HasExited) proc.Kill(); proc.WaitForExit(2000); } catch (InvalidOperationException) { }
                try { File.Delete(path); } catch (IOException) { }
            }
        }
    }

    static string LastLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "unbekannter Fehler";
}
