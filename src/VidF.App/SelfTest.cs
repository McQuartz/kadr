using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using VidF.Core;

namespace VidF.App;

/// <summary>Fährt die echte Oberfläche durch: Kadr --selftest video.mp4 ausgabeordner. Rückgabe 0 heißt alles gut.</summary>
static class SelfTest
{
    static readonly List<string> Log = [];
    static string _out = "";

    static string Memory() { using var p = Process.GetCurrentProcess(); return $"        Speicher jetzt {p.WorkingSet64 >> 20} MB, davon Bildpuffer {GC.GetTotalMemory(false) >> 20} MB verwaltet"; }
    static void Note(string s) { Log.Add(s); File.WriteAllLines(Path.Combine(_out, "selbsttest.txt"), Log); }
    static void Must(bool ok, string what) { Note((ok ? "ok      " : "FEHLER  ") + what); if (!ok) throw new InvalidOperationException(what); }

    public static async Task<int> Run(MainWindow w, string video, string output)
    {
        _out = output;
        Directory.CreateDirectory(output);
        try
        {
            var watch = Stopwatch.StartNew();
            w.OpenFiles([video]);
            await Until(() => w.LastShown is { Approximate: false }, 60000);
            var s = w.Current!;
            Note($"        {s.Info.Codec} {s.Info.Width}x{s.Info.Height}, {s.Count} Frames, erstes Bild nach {watch.ElapsedMilliseconds} ms");

            await Steps(w, "Vorwärts Schritt für Schritt", Enumerable.Range(1, Math.Min(150, s.Count - 1)));
            int end = w.Current!.Frame;
            await Steps(w, "Rückwärts Schritt für Schritt", Enumerable.Range(1, Math.Min(150, end)).Select(i => end - i));
            var rnd = new Random(4);
            await Steps(w, "Zufällige Sprünge", Enumerable.Range(0, 25).Select(_ => rnd.Next(s.Count)));

            // Ziehen: alle 8 ms ein neues Ziel. Gemessen wird, wie oft sich das Bild ändert und wie flüssig die Oberfläche bleibt.
            int shown = 0; double worst = 0; long last = Stopwatch.GetTimestamp();
            void Count() => shown++;
            w.FrameShown += Count;
            var beat = new DispatcherTimer(TimeSpan.FromMilliseconds(8), DispatcherPriority.Input, (_, _) => { worst = Math.Max(worst, Stopwatch.GetElapsedTime(last).TotalMilliseconds); last = Stopwatch.GetTimestamp(); });
            beat.Start();
            watch.Restart();
            while (watch.ElapsedMilliseconds < 3000) { w.Go((int)(s.Count * (0.5 + 0.45 * Math.Sin(watch.ElapsedMilliseconds / 700.0)))); await Task.Delay(8); }
            Note($"        Ziehen: {shown / 3.0:0} neue Bilder pro Sekunde, längste Pause der Oberfläche {worst:0} ms");
            int target = s.Frame;
            await Until(() => w.LastShown is { Approximate: false } r && r.Frame == target, 10000);
            Must(true, "Nach dem Ziehen steht der exakte Frame");

            Note(Memory());

            shown = 0; worst = 0;
            int ticks = 0; bool ticking = true;
            void Raf(TimeSpan _) { ticks++; if (ticking) w.RequestAnimationFrame(Raf); }
            w.RequestAnimationFrame(Raf);
            w.Go(0); await Until(() => w.LastShown?.Frame == 0, 5000);
            w.Play(1); await Task.Delay(2500); w.Play(0); ticking = false;
            Note($"        Abspielen: {shown / 2.5:0} Bilder pro Sekunde (Video {s.Index.AverageFps:0.##}, Bildschirm {ticks / 2.5:0}), längste Pause {worst:0} ms");
            beat.Stop(); w.FrameShown -= Count;

            Note(Memory());
            w.Find<ComboBox>("GridStep")!.SelectedIndex = 0;
            // Sehr lange Videos brauchen dafür Minuten, das läuft nur auf Wunsch mit.
            if (s.Count < 20000 || Environment.GetEnvironmentVariable("VIDF_SELFTEST_LANG") == "1")
            {
                watch.Restart();
                await w.Analyse(s);
                Must(s.Analysis != null, $"Analyse: {s.Cuts.Length} Schnitte, {s.DuplicateCount} doppelte, {s.Count / Math.Max(0.1, watch.Elapsed.TotalSeconds):0} Frames pro Sekunde");
                Note(Memory());
            }
            int mid = s.Cuts.Length > 1 ? s.Cuts[1] + 12 : s.Count / 2;
            s.SetMarks([mid - 40, mid, mid + 3, mid + 90]); s.In = mid - 20; s.Out = Math.Min(s.Count - 1, mid + 40);
            w.Go(mid); w.MarksChanged();
            await Shot(w, "1-einzelbild");
            var line = w.Find<Timeline>("Line")!;
            line.SetView(mid - 7, 14);
            await Shot(w, "2-einzelne-frames");
            // Ruhiges Durchschalten bei vorhandenen Vorschaubildern: Es darf nie eins davon in der großen Ansicht aufblitzen.
            var view = w.Find<Viewer>("View")!; int blur = view.StandIns;
            for (int i = 0; i < 12; i++) { w.StepBy(i < 6 ? 1 : -1); await Task.Delay(150); }
            Must(view.StandIns == blur, $"Durchschalten ohne Wackeln: {view.StandIns - blur} Mal unscharf");
            w.Find<RadioButton>("PGrid")!.IsChecked = true;
            await Shot(w, "3-raster");
            w.Find<RadioButton>("PSingle")!.IsChecked = true;
            w.Go(mid - 10); w.Pin(); w.Go(mid + 20); w.Find<ComboBox>("CompareKind")!.SelectedIndex = 1;
            await Shot(w, "4-vergleich");
            w.Find<RadioButton>("PSingle")!.IsChecked = true;
            w.Find<Expander>("CropBox")!.IsExpanded = true;
            w.Find<ComboBox>("CropKind")!.SelectedIndex = 7;
            await Shot(w, "5-zuschnitt");
            w.Find<ComboBox>("CropKind")!.SelectedIndex = 0;
            w.Find<Expander>("CropBox")!.IsExpanded = false;
            w.Find<Viewer>("View")!.SetZoom(20);
            await Shot(w, "6-pixel");
            w.Find<Viewer>("View")!.SetZoom(0);

            w.SetTheme(true);
            await Shot(w, "7-hell");
            w.Find<RadioButton>("PGrid")!.IsChecked = true;
            await Shot(w, "8-hell-raster");
            w.Find<RadioButton>("PSingle")!.IsChecked = true;
            w.SetTheme(false);

            foreach (var f in Enum.GetValues<ExportFormat>())
            {
                w.Find<ComboBox>("EFormat")!.SelectedIndex = (int)f;
                w.Find<ComboBox>("EWhat")!.SelectedIndex = f is ExportFormat.Png or ExportFormat.Jpg ? 0 : 2;
                var o = w.BuildExport()! with { Folder = Path.Combine(output, "export") };
                var r = await w.Export(o);
                Must(r is { Skipped: 0 } && File.Exists(r.FirstFile) && new FileInfo(r.FirstFile).Length > 500, $"Export {f}: {r?.Written} Datei(en)");
                Note(Memory());
            }
            if (OperatingSystem.IsWindows()) await w.CopyFrame();
            using var p = Process.GetCurrentProcess();
            Note($"        Arbeitsspeicher höchstens {p.PeakWorkingSet64 >> 20} MB, Bildspeicher {s.Frames!.CacheBytes >> 20} MB");
            w.Find<ComboBox>("EFormat")!.SelectedIndex = 0;
            Note("Alles bestanden");
            return 0;
        }
        catch (Exception e) { Note("ABBRUCH " + e); return 1; }
    }

    static async Task Steps(MainWindow w, string name, IEnumerable<int> frames)
    {
        var times = new List<double>();
        foreach (int f in frames)
        {
            long t = Stopwatch.GetTimestamp();
            w.Go(f);
            await Until(() => w.LastShown is { Approximate: false } r && r.Frame == f, 10000);
            times.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
            if (w.LastShown!.Actual != f) Must(false, $"{name}: Frame {f} zeigt {w.LastShown.Actual}");
        }
        times.Sort();
        Must(true, $"{name}: meist {times[times.Count / 2]:0.0} ms, 95 % unter {times[(int)(times.Count * 0.95)]:0.0} ms, höchstens {times[^1]:0.0} ms");
    }

    static async Task Until(Func<bool> done, int ms)
    {
        var end = Environment.TickCount64 + ms;
        while (!done())
        {
            if (Environment.TickCount64 > end) throw new TimeoutException();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Yield();
        }
    }

    static async Task Shot(MainWindow w, string name)
    {
        await Task.Delay(1500);
        var bmp = new RenderTargetBitmap(new PixelSize((int)w.Bounds.Width, (int)w.Bounds.Height));
        bmp.Render(w);
        using var fs = File.Create(Path.Combine(_out, name + ".png"));
        bmp.Save(fs, new PngBitmapEncoderOptions());
    }
}
