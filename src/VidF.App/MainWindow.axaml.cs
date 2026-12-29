using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VidF.Core;

namespace VidF.App;

public sealed class MediaItem(string path) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    void Set<T>(ref T field, T value, string name) { field = value; PropertyChanged?.Invoke(this, new(name)); }
    Bitmap? _thumb; string _detail = "Wird gelesen"; double _progress; bool _loading = true;

    public string Path { get; } = path;
    public string Name { get; } = System.IO.Path.GetFileName(path);
    public Session? Session { get; set; }
    public CancellationTokenSource Cancel { get; } = new();
    public Bitmap? Thumb { get => _thumb; set => Set(ref _thumb, value, nameof(Thumb)); }
    public string Detail { get => _detail; set => Set(ref _detail, value, nameof(Detail)); }
    public double Progress { get => _progress; set => Set(ref _progress, value, nameof(Progress)); }
    public bool Loading { get => _loading; set => Set(ref _loading, value, nameof(Loading)); }
}

public sealed class MarkItem(int frame, string time) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    Bitmap? _thumb;
    public int Frame => frame;
    public string Number { get; } = Drawing.Number(frame);
    public string Time => time;
    public Bitmap? Thumb { get => _thumb; set { _thumb = value; PropertyChanged?.Invoke(this, new(nameof(Thumb))); } }
}

public partial class MainWindow : Window
{
    readonly ObservableCollection<MediaItem> _media = [];
    readonly ThumbImages _images = new();
    readonly Settings _settings = Settings.Load();
    readonly Stopwatch _clock = new();
    Session? _s;
    MediaItem? _item;
    int[] _timelineWants = [], _gridWants = [];
    MarkItem[] _markItems = [];
    bool _thumbTick, _updating;
    double _speed, _playFrom;
    CancellationTokenSource? _export, _analysis;
    Session? _analysing;
    string _exportFolder = "";
    PixelImage? _shownPixels, _pinnedPixels;
    int _pinnedShown = -1;
    /// <summary>Seit wann ein angefragtes Bild aussteht, 0 heißt: nichts offen.</summary>
    long _waitingSince;

    /// <summary>Zuletzt wirklich gezeigter Frame. Für Selbsttest und Messung.</summary>
    internal FrameReady? LastShown { get; private set; }
    internal event Action? FrameShown;
    internal Session? Current => _s;

    public MainWindow()
    {
        InitializeComponent();
        SetTheme(_settings.Light);
        ActualThemeVariantChanged += (_, _) =>
        {
            Drawing.LoadColors(ActualThemeVariant);
            foreach (var v in this.GetVisualDescendants()) v.InvalidateVisual();
        };
        Media.ItemsSource = _media;
        Line.Images = Tiles.Images = _images;
        Tiles.Bar = TileBar;
        CompareKind.SelectedIndex = 0; GridStep.SelectedIndex = 2; CropKind.SelectedIndex = 0;
        EWhat.SelectedIndex = 0; EFormat.SelectedIndex = _settings.Format;
        EName.Text = _settings.Pattern;
        SetFolder(_settings.Folder);

        void On(Button b, Action a) => b.Click += (_, _) => a();
        void Menu(MenuItem b, Action a) => b.Click += (_, _) => a();
        On(BOpen, Pick); On(BOpenBig, Pick); Menu(MOpen, Pick); Menu(MClose, CloseCurrent); Menu(MQuit, Close);
        Menu(MExport, StartExport); On(BExport, StartExport); Menu(MCopy, Copy); On(BCopy, Copy);
        Menu(MUndo, () => { if (_s?.Undo() == true) MarksChanged(); }); Menu(MRedo, () => { if (_s?.Redo() == true) MarksChanged(); });
        Menu(MClearMarks, ClearMarks); On(BClearMarks, ClearMarks);
        Menu(MMark, Mark); BMark.Click += (_, _) => Mark();
        Menu(MPin, Pin); On(BPin, Pin);
        Menu(MIn, () => SetRange(true)); Menu(MOut, () => SetRange(false)); On(BIn, () => SetRange(true)); On(BOut, () => SetRange(false)); Menu(MClearRange, ClearRange);
        Menu(MGoto, FocusTime); Menu(MFit, () => View.SetZoom(0)); Menu(M100, () => View.SetZoom(1));
        Menu(MAll, ShowAll); On(BAll, ShowAll); Menu(MFrames, ShowFrames); On(BSingle, ShowFrames);
        Menu(MDark, () => ChooseTheme(false)); Menu(MLight, () => ChooseTheme(true));
        Menu(MKeys, ShowKeys); Menu(MAbout, ShowAbout);
        On(BZoom, () => View.SetZoom(View.IsFit ? 1 : 0));
        On(BBack, () => StepBy(-1)); On(BNext, () => StepBy(1)); On(BBack10, () => StepBy(-10)); On(BNext10, () => StepBy(10));
        On(BCutPrev, () => JumpCut(-1)); On(BCutNext, () => JumpCut(1)); On(BPlay, () => Play(_speed == 0 ? 1 : 0));
        On(BAnalyse, ToggleAnalysis); On(BSharp, FindSharpest); On(BFolder, PickFolder); On(BReveal, Reveal);
        On(OverlayClose, () => Overlay.IsVisible = false);

        Media.SelectionChanged += (_, _) => { if (Media.SelectedItem is MediaItem { Session: { } } m) Select(m); };
        Marks.SelectionChanged += (_, _) => { if (!_updating && Marks.SelectedItem is MarkItem m) Go(m.Frame); };
        foreach (var p in new[] { PSingle, PGrid, PCompare }) p.IsCheckedChanged += (_, _) => { if (new[] { PSingle, PGrid, PCompare }.Count(x => x.IsChecked == true) == 1) PageChanged(); };
        CompareKind.SelectionChanged += (_, _) => PageChanged();
        GridStep.SelectionChanged += (_, _) => FillGrid();
        TileSize.PropertyChanged += (_, e) => { if (e.Property == Slider.ValueProperty) Tiles.TileWidth = TileSize.Value; };
        TimeZoom.PropertyChanged += (_, e) => { if (e.Property == Slider.ValueProperty && !_updating) Line.ZoomLevel = TimeZoom.Value; };
        CDup.IsCheckedChanged += (_, _) => { if (_s != null && !_updating) { _s.HideDuplicates = CDup.IsChecked == true; FillGrid(); UpdateExport(); } };

        Line.Seek += f => { Play(0); Go(f); };
        Line.MarkRequested += f => { _s?.ToggleMark(f); MarksChanged(); };
        Line.ViewChanged += () => { _updating = true; TimeZoom.Value = Line.ZoomLevel; _updating = false; };
        Line.Wanted += w => { _timelineWants = w; WantThumbs(); };
        Tiles.Seek += f => { Play(0); Go(f); };
        Tiles.Open += f => { Go(f); PSingle.IsChecked = true; };
        Tiles.MarkRequested += (list, on) => { if (_s != null) { _s.SetMarks(on ? _s.Marks.Union(list) : _s.Marks.Except(list)); MarksChanged(); } };
        Tiles.Wanted += w => { _gridWants = w; WantThumbs(); };

        View.ZoomChanged += () => { UpdateZoom(); };
        View.CropChanged += c => { if (_s != null) { _s.Crop = c; ShowCrop(); UpdateExport(); } };
        CropKind.SelectionChanged += (_, _) => ApplyCropKind();
        foreach (var b in new[] { CX, CY, CW, CH }) Commit(b, CropTyped);
        foreach (var b in new[] { ENth, EQuality, EFps, EWidth }) b.TextChanged += (_, _) => UpdateExport();
        EName.TextChanged += (_, _) => UpdateExport();
        EWhat.SelectionChanged += (_, _) => UpdateExport();
        EFormat.SelectionChanged += (_, _) => UpdateExport();
        Commit(TimeBox, () => { if (_s != null && _s.Time.Parse(TimeBox.Text ?? "", _s.Frame) is { } f) Go(f); ShowPosition(); });

        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        DragDrop.AddDropHandler(this, OnDrop);
        Opened += (_, _) => FitScreen();
        TransportBar.SizeChanged += (_, e) =>
        {
            // Auf kleinen Bildschirmen haben die Knöpfe Vorrang. Die Framenummer steht dann weiter im Zeitlineal.
            bool wide = e.NewSize.Width >= 640;
            if (FrameText.IsVisible == wide) return;
            Dispatcher.UIThread.Post(() =>
            {
                FrameText.IsVisible = TotalText.IsVisible = wide;
                Grid.SetColumn(Transport, wide ? 1 : 0);
                Grid.SetColumnSpan(Transport, wide ? 1 : 3);
                Transport.HorizontalAlignment = wide ? Avalonia.Layout.HorizontalAlignment.Stretch : Avalonia.Layout.HorizontalAlignment.Right;
            });
        };
        DragDrop.AddDragOverHandler(this, (_, e) => { bool ok = e.DataTransfer.Contains(DataFormat.File); e.DragEffects = ok ? DragDropEffects.Copy : DragDropEffects.None; DropHint.IsVisible = ok; });
        DragDrop.AddDragLeaveHandler(this, (_, _) => DropHint.IsVisible = false);
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => ShowMemory());
        timer.Start();
        Closing += (_, _) =>
        {
            _export?.Cancel(); _analysis?.Cancel();
            _settings.Format = EFormat.SelectedIndex; _settings.Pattern = EName.Text ?? ""; _settings.Folder = _exportFolder; _settings.Save();
            foreach (var m in _media) { m.Cancel.Cancel(); m.Session?.Store(); }
        };
        UpdateExport();
        ShowEmpty();
    }

    static void Commit(TextBox box, Action apply)
    {
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { apply(); e.Handled = true; TopLevel.GetTopLevel(box)?.FocusManager?.Focus(null); } };
        box.LostFocus += (_, _) => apply();
        box.GotFocus += (_, _) => Dispatcher.UIThread.Post(box.SelectAll);
    }

    /// <summary>Auch der Rahmen der Dialoge folgt, deshalb gilt das Design für die ganze App.</summary>
    internal void SetTheme(bool light)
    {
        var theme = light ? ThemeVariant.Light : ThemeVariant.Dark;
        Drawing.LoadColors(theme);
        Application.Current!.RequestedThemeVariant = theme;
        MLight.IsChecked = light; MDark.IsChecked = !light;
    }

    void ChooseTheme(bool light) { SetTheme(light); _settings.Light = light; _settings.Save(); }

    void ShowEmpty() => Empty.IsVisible = _media.Count == 0;
    void Say(string text) => Status.Text = text;
    void Message(string title, string text) { OverlayTitle.Text = title; OverlayText.Text = text; Overlay.IsVisible = true; OverlayClose.Focus(); }

    // ---------- Öffnen und wechseln

    async void Pick()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Videos öffnen", AllowMultiple = true,
            FileTypeFilter =
            [
                new("Videos") { Patterns = [.. "mp4 mov m4v mkv webm avi wmv flv ts mts m2ts mpg mpeg vob 3gp ogv gif mxf y4m h264 h265 hevc asf divx".Split(' ').Select(x => "*." + x)] },
                FilePickerFileTypes.All,
            ],
        });
        OpenFiles(files.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    void OnDrop(object? sender, DragEventArgs e)
    {
        DropHint.IsVisible = false;
        var paths = (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>();
        OpenFiles(paths.SelectMany<string, string>(p => Directory.Exists(p) ? Directory.EnumerateFiles(p).Order() : new[] { p }));
    }

    public void OpenFiles(IEnumerable<string> paths)
    {
        MediaItem? first = null;
        foreach (var p in paths.Select(Path.GetFullPath).Distinct())
        {
            if (_media.FirstOrDefault(m => m.Path == p) is { } known) { if (known.Session != null) Select(known); continue; }
            var item = new MediaItem(p);
            _media.Add(item);
            first ??= item;
            _ = Load(item, item == first);
        }
        ShowEmpty();
    }

    static readonly SemaphoreSlim Loading = new(2);

    internal async Task Load(MediaItem item, bool select)
    {
        try
        {
            await Loading.WaitAsync(item.Cancel.Token);
            try { item.Session = await Session.OpenAsync(item.Path, new Progress<double>(p => item.Progress = p), item.Cancel.Token); }
            finally { Loading.Release(); }
            if (item.Cancel.IsCancellationRequested) { item.Session.Dispose(); return; }
            var i = item.Session.Info;
            item.Detail = $"{i.Width}×{i.Height}  {item.Session.Count.ToString("N0", Drawing.De)} Frames";
            item.Loading = false;
            var session = item.Session;
            if (select || _s == null) Select(item);
            item.Thumb = await Task.Run(() =>
            {
                using var d = session.Source.Fork(1); using var c = new Converter(i);
                using var f = d.Get(Math.Min(session.Count - 1, session.Count / 10));
                return f == null ? null : Drawing.ToBitmap(c.Convert(f, 160, true));
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (item.Session == null) { _media.Remove(item); ShowEmpty(); }
            if (e is not VideoException) CrashLog.Write(e);
            Message(item.Name + " lässt sich nicht öffnen", e is VideoException ? e.Message : "Unerwarteter Fehler: " + e.Message);
        }
    }

    void Select(MediaItem item)
    {
        if (_item == item || item.Session is not { } s) return;
        Play(0);
        if (_s != null) { _s.Store(); _s.Frames!.Ready -= OnFrame; _s.Frames.Failed -= OnFailed; _s.Thumbs!.Ready -= OnThumb; _s.Deactivate(); }
        _item = item; _s = s;
        Media.SelectedItem = item;
        _images.Clear();
        _shownPixels = _pinnedPixels = null; _pinnedShown = -1; LastShown = null; _waitingSince = 0;
        View.Show(null); View.ShowPinned(null); View.ShowDifference(null);
        s.Activate();
        s.Frames!.Ready += OnFrame; s.Frames.Failed += OnFailed; s.Thumbs!.Ready += OnThumb;
        View.FullSize = new Size(s.Info.Width, s.Info.Height);
        View.SetZoom(0);
        Line.Session = Tiles.Session = s;
        Line.SetView(s.ViewStart, s.ViewSpan);
        Title = s.Name + " – Kadr";
        TitleText.Text = s.Name;
        ClipTitle.Text = s.Name;
        TotalText.Text = $"{s.Time.Format(s.Count - 1)}   {s.Count.ToString("N0", Drawing.De)} Frames";
        _updating = true; CDup.IsChecked = s.HideDuplicates; CropKind.SelectedIndex = s.Crop == null ? 0 : 1; _updating = false;
        ShowCrop();
        PageChanged();
        MarksChanged();
        ShowAnalysis();
        Say(string.Join("   ", new[]
        {
            s.Info.Codec.ToUpperInvariant(), $"{s.Info.Width}×{s.Info.Height}",
            s.Time.Variable ? $"schwankende Bildrate, im Schnitt {s.Index.AverageFps.ToString("0.##", Drawing.De)} fps" : $"{s.Index.AverageFps.ToString("0.###", Drawing.De)} fps",
            s.Info.IsHdr ? "HDR, für die Anzeige umgerechnet" : "",
        }.Where(x => x != "")));
        int f = s.Frame;
        s.Frame = -1;
        Go(f);
    }

    void CloseCurrent()
    {
        if (_item is not { } item || _s is not { } s) return;
        Play(0);
        if (_analysing == s) _analysis?.Cancel();
        s.Frames!.Ready -= OnFrame; s.Frames.Failed -= OnFailed; s.Thumbs!.Ready -= OnThumb;
        int i = _media.IndexOf(item);
        _media.Remove(item);
        _item = null; _s = null;
        Line.Session = Tiles.Session = null;
        View.Show(null); View.FullSize = default;
        // Analyse und Export arbeiten mit eigenen Decodern, das Verzeichnis selbst bleibt gültig.
        s.Dispose();
        Title = TitleText.Text = "Kadr"; ClipTitle.Text = TotalText.Text = FrameText.Text = TimeBox.Text = "";
        Marks.ItemsSource = null; Say("");
        if (_media.Where(m => m.Session != null).ElementAtOrDefault(Math.Min(i, _media.Count - 1)) is { } next) Select(next);
        ShowEmpty(); UpdateExport();
    }

    // ---------- Position und Wiedergabe

    internal void Go(int frame)
    {
        if (_s is not { } s) return;
        frame = Math.Clamp(frame, 0, s.Count - 1);
        if (s.IsHidden(frame) && _speed == 0) frame = s.Step(frame, 0);
        if (frame == s.Frame) return;
        s.Frame = frame;
        s.Frames!.PreviewWidth = PCompare.IsChecked == true ? 0 : View.NeededWidth;
        s.Frames.Request(frame);
        long now = Environment.TickCount64;
        // Zurück auf dem Bild, das schon da ist: Dafür kommt kein neues mehr.
        if (LastShown is { Approximate: false } r && r.Frame == frame) { _waitingSince = 0; View.HideStandIn(); }
        else if (_waitingSince == 0) _waitingSince = now;
        // Kommt der Decoder beim Ziehen nicht hinterher, überbrückt das nächste kleine Vorschaubild. Nur dann:
        // Vor jedem normalen Schritt kurz das unscharfe Bild zu zeigen, sieht wie Wackeln aus.
        if (_speed == 0 && _waitingSince > 0 && now - _waitingSince > 100 && _images.Nearest(frame) is { } n
            && Math.Abs(n.Frame - frame) < Math.Abs((LastShown?.Actual ?? int.MaxValue / 2) - frame)) { View.ShowStandIn(n.Image); FrameShown?.Invoke(); }
        ShowPosition();
        Line.Follow();
        if (GridHost.IsVisible) Tiles.KeepVisible();
    }

    internal void StepBy(int n) { if (_s != null) { Play(0); Go(_s.Step(_s.Frame, n)); } }

    void JumpCut(int dir)
    {
        if (_s is not { } s) return;
        Play(0);
        if (s.Analysis == null) { Say("Für Schnitte erst rechts „Video analysieren“ drücken."); return; }
        Go(dir > 0 ? s.NextCut(s.Frame) : s.PreviousCut(s.Frame));
    }

    void ShowPosition()
    {
        if (_s is not { } s) return;
        int f = s.Frame;
        if (!TimeBox.IsFocused) TimeBox.Text = s.Time.Format(f);
        FrameText.Text = "Frame " + Drawing.Number(f);
        BMark.IsChecked = s.Marks.Contains(f);
        double t = s.Index.Time(f);
        ITime.Text = t.ToString("N3", Drawing.De) + " s";
        IDur.Text = (s.Index.FrameDuration(f) * 1000).ToString("0.0", Drawing.De) + " ms";
        IKind.Text = s.Index.KeyAtOrBefore(f) == f ? "Keyframe" : "Zwischenbild";
        ISharp.Text = s.Analysis is { } a && a.Sharpness[f] is >= 0 and var q ? q.ToString("0", Drawing.De) : "nicht analysiert";
        if (EWhat.SelectedIndex == 1) UpdateExport();
    }

    internal void Play(double speed)
    {
        if (_s is not { } s) return;
        if (speed == _speed) return;
        bool start = _speed == 0 && speed != 0;
        _speed = speed;
        PlayIcon.Data = Geometry.Parse(speed == 0 ? "M1 0L13 7L1 14z" : "M1 0h4v14H1z M9 0h4v14H9z");
        if (speed == 0) { _clock.Reset(); return; }
        if (start && speed > 0 && s.Frame >= s.Count - 1) Go(0);
        _playFrom = s.Index.Time(s.Frame);
        _clock.Restart();
        if (start) RequestAnimationFrame(Tick);
    }

    void Tick(TimeSpan _)
    {
        if (_speed == 0 || _s is not { } s) return;
        double t = _playFrom + _clock.Elapsed.TotalSeconds * _speed;
        int f = s.Index.AtTime(t);
        Go(f);
        if (t < 0 || t >= s.Index.Duration) { Play(0); return; }
        RequestAnimationFrame(Tick);
    }

    void OnFrame(FrameReady r)
    {
        // Läuft im Decoder-Thread: Das Bild ist fertig, bevor die Oberfläche es anfasst.
        var bmp = Drawing.ToBitmap(r.Image);
        var source = _s;
        Dispatcher.UIThread.Post(() =>
        {
            if (_s != source || _s == null) { bmp.Dispose(); return; }
            View.Show(bmp);
            LastShown = r;
            _waitingSince = 0;
            _shownPixels = r.Image;
            if (r.Actual != r.Frame && !r.Approximate) Say($"Frame {Drawing.Number(r.Frame)} ist im Video beschädigt. Du siehst Frame {Drawing.Number(r.Actual)}.");
            if (PCompare.IsChecked == true && !r.Approximate) UpdateDifference();
            FrameShown?.Invoke();
        }, DispatcherPriority.Render);
    }

    void OnFailed(string text) => Dispatcher.UIThread.Post(() => { _waitingSince = 0; Say(text); });

    void OnThumb(int frame)
    {
        if (_thumbTick) return;
        _thumbTick = true;
        // Mehrere fertige Bilder zu einem Zeichenvorgang bündeln.
        Dispatcher.UIThread.Post(() => DispatcherTimer.RunOnce(() =>
        {
            _thumbTick = false;
            Line.InvalidateVisual();
            if (GridHost.IsVisible) Tiles.InvalidateVisual();
            foreach (var m in _markItems) if (m.Thumb == null) m.Thumb = _images.Get(_s?.Thumbs, m.Frame);
        }, TimeSpan.FromMilliseconds(40)));
    }

    void WantThumbs()
    {
        IEnumerable<int> all = GridHost.IsVisible ? _gridWants.Concat(_timelineWants) : _timelineWants;
        _s?.Thumbs?.Want(all.Concat(_markItems.Where(m => m.Thumb == null).Take(200).Select(m => m.Frame)));
    }

    void ShowMemory()
    {
        using var p = Process.GetCurrentProcess();
        Memory.Text = "Speicher " + Exporter.Size(p.WorkingSet64);
    }

    void UpdateZoom()
    {
        BZoom.Content = View.IsFit ? $"Einpassen {View.ZoomPercent:0} %" : $"{View.ZoomPercent:0} %";
        if (_s?.Frames is { } f) f.PreviewWidth = PCompare.IsChecked == true ? 0 : View.NeededWidth;
    }

    // ---------- Markieren, Bereich, Vergleich

    internal void Mark() { if (_s is { } s) { s.ToggleMark(s.Frame); MarksChanged(); } }
    void ClearMarks() { if (_s is { Marks.Count: > 0 } s) { s.SetMarks([]); MarksChanged(); Say("Markierungen gelöscht. Mit Strg+Z holst du sie zurück."); } }
    void RemoveMark(object? sender, RoutedEventArgs e) { if (sender is Button { Tag: MarkItem m }) { _s?.ToggleMark(m.Frame); MarksChanged(); } }

    internal void MarksChanged()
    {
        if (_s is not { } s) return;
        var old = _markItems.ToDictionary(m => m.Frame);
        _markItems = [.. s.Marks.Select(f => old.GetValueOrDefault(f) is { } m && ReferenceEquals(m.Thumb, null) == false ? m : new MarkItem(f, s.Time.Format(f)) { Thumb = _images.Get(s.Thumbs, f) })];
        _updating = true; Marks.ItemsSource = _markItems; _updating = false;
        MarkTitle.Text = s.Marks.Count == 0 ? "Markierungen" : $"Markierungen ({s.Marks.Count.ToString("N0", Drawing.De)})";
        BMark.IsChecked = s.Marks.Contains(s.Frame);
        if (GridStep.SelectedIndex == 6) FillGrid();
        WantThumbs();
        Line.InvalidateVisual(); Tiles.InvalidateVisual();
        UpdateExport();
    }

    void SetRange(bool start)
    {
        if (_s is not { } s) return;
        if (start) { s.In = s.Frame; if (s.Out < s.In) s.Out = null; } else { s.Out = s.Frame; if (s.In > s.Out) s.In = null; }
        s.Store();
        if (EWhat.SelectedIndex != 2 && s is { In: not null, Out: not null, Marks.Count: 0 }) EWhat.SelectedIndex = 2;
        Line.InvalidateVisual(); UpdateExport(); ShowAnalysis();
    }

    void ClearRange() { if (_s is { } s) { s.In = s.Out = null; s.Store(); Line.InvalidateVisual(); UpdateExport(); ShowAnalysis(); } }

    internal async void Pin()
    {
        if (_s is not { } s) return;
        s.Pinned = s.Frame;
        PCompare.IsChecked = true;
        await LoadPinned();
    }

    async Task LoadPinned()
    {
        if (_s is not { } s) return;
        int f = s.Pinned ??= s.Frame;
        CompareInfo.Text = $"A: Frame {Drawing.Number(f)}";
        if (_pinnedShown == f) { UpdateDifference(); return; }
        try
        {
            var img = LastShown is { Approximate: false } l && l.Actual == f && l.Image.Width == s.Info.Width ? l.Image
                : await Task.Run(() => { using var d = s.Source.Fork(0); using var c = new Converter(s.Info); using var x = d.Get(f); return x == null ? null : c.Convert(x); });
            if (_s != s || s.Pinned != f || img == null) return;
            _pinnedShown = f; _pinnedPixels = img;
            View.ShowPinned(Drawing.ToBitmap(img));
            UpdateDifference();
        }
        catch (VideoException e) { Say(e.Message); }
    }

    async void UpdateDifference()
    {
        if (CompareKind.SelectedIndex != 2 || PCompare.IsChecked != true || _pinnedPixels is not { } a || _shownPixels is not { } b || a.Width != b.Width || a.Height != b.Height) return;
        var bmp = await Task.Run(() =>
        {
            var d = new PixelImage(a.Width, a.Height);
            // Vierfach verstärkt, damit auch kleine Unterschiede auffallen.
            Parallel.For(0, a.Height, y =>
            {
                int i = y * a.Stride, end = i + a.Stride;
                for (; i < end; i++) d.Data[i] = (i & 3) == 3 ? (byte)255 : (byte)Math.Min(255, Math.Abs(a.Data[i] - b.Data[i]) * 4);
            });
            return Drawing.ToBitmap(d);
        });
        if (_shownPixels == b && _pinnedPixels == a) View.ShowDifference(bmp); else bmp.Dispose();
    }

    void PageChanged()
    {
        bool grid = PGrid.IsChecked == true, compare = PCompare.IsChecked == true;
        GridHost.IsVisible = GridBar.IsVisible = grid;
        View.IsVisible = BZoom.IsVisible = !grid;
        CompareBar.IsVisible = compare;
        View.Mode = compare ? (CompareMode)(CompareKind.SelectedIndex + 1) : CompareMode.Off;
        UpdateZoom();
        if (_s == null) return;
        if (compare) _ = LoadPinned();
        if (grid) { FillGrid(); Tiles.Reannounce(); Tiles.Focus(); }
        WantThumbs();
    }

    void FillGrid()
    {
        if (_s is not { } s || !GridHost.IsVisible) return;
        double fps = s.Index.AverageFps;
        IReadOnlyList<int> Every(double seconds)
        {
            var list = new List<int>();
            for (double t = 0; t < s.Index.Duration; t += seconds) { int f = s.Step(s.Index.AtTime(t), 0); if (list.Count == 0 || list[^1] < f) list.Add(f); }
            return list;
        }
        var all = s.VisibleFrames;
        Tiles.SetItems(GridStep.SelectedIndex switch
        {
            0 => all,
            1 => [.. Enumerable.Range(0, (all.Count + 9) / 10).Select(i => all[i * 10])],
            2 => Every(1), 3 => Every(10), 4 => Every(60),
            5 => s.Analysis == null ? [] : s.SceneStarts,
            _ => [.. s.Marks],
        });
        if (GridStep.SelectedIndex == 5 && s.Analysis == null) Say("Für Szenen erst rechts „Video analysieren“ drücken.");
    }

    void ShowAll() => Line.SetView(0, _s?.Count ?? 1);
    void ShowFrames() { Line.ZoomLevel = 1; if (_s is { } s) { double span = Math.Max(3, Line.Bounds.Width / Line.TileWidth); Line.SetView(s.Frame + 0.5 - span / 2, span); } }

    // ---------- Analyse

    void ShowAnalysis()
    {
        bool running = _analysing != null;
        AnalyseBar.IsVisible = running;
        BAnalyse.Content = running ? "Abbrechen" : _s?.Analysis != null ? "Neu analysieren" : "Video analysieren";
        CDup.IsEnabled = _s?.Duplicates != null;
        BSharp.IsEnabled = _s != null && !running;
        BSharp.Content = _s?.HasRange == true ? "Schärfstes Frame im Bereich" : "Schärfstes Frame in der Szene";
        if (running) return;
        AnalyseText.Text = _s is not { } s ? "" : s.Analysis == null
            ? "Findet Schnitte, doppelte Frames und die Schärfe jedes Bildes."
            : $"{Findings(s)}";
    }

    void ToggleAnalysis() { if (_analysing != null) _analysis!.Cancel(); else if (_s != null) _ = Analyse(_s); }

    static string Findings(Session s)
    {
        int c = s.Cuts.Length, d = s.DuplicateCount;
        return $"{c.ToString("N0", Drawing.De)} {(c == 1 ? "Schnitt" : "Schnitte")}, {(d == 1 ? "1 doppelter Frame" : d.ToString("N0", Drawing.De) + " doppelte Frames")}";
    }

    internal async Task Analyse(Session s)
    {
        var a = new Analysis(s.Count);
        if (!await RunAnalysis(s, a, 0, s.Count - 1)) return;
        s.SetAnalysis(a);
        await Task.Run(() => a.Save(s.Info));
        if (_s != s) return;
        ShowPosition(); ShowAnalysis(); FillGrid(); UpdateExport(); Line.InvalidateVisual();
        Say($"Analyse fertig: {Findings(s)}.");
    }

    async Task<bool> RunAnalysis(Session s, Analysis a, int from, int to)
    {
        if (_analysing != null) return false;
        _analysing = s; _analysis = new CancellationTokenSource();
        var ct = _analysis.Token;
        AnalyseBar.Value = 0; ShowAnalysis();
        var watch = Stopwatch.StartNew();
        var progress = new Progress<double>(p =>
        {
            if (_analysing != s) return;
            AnalyseBar.Value = p;
            var left = TimeSpan.FromSeconds(watch.Elapsed.TotalSeconds / Math.Max(p, 0.001) * (1 - p));
            AnalyseText.Text = $"{p * 100:0} % " + (watch.ElapsedMilliseconds < 2000 ? "" : left.TotalSeconds > 90 ? $"noch etwa {left.TotalMinutes:0} min" : $"noch etwa {Math.Max(1, left.TotalSeconds):0} s");
        });
        try
        {
            await Task.Run(() => { using var d = s.Source.Fork(0); Analyzer.Run(d, a, from, to, progress, ct); }, ct);
            return true;
        }
        catch (OperationCanceledException) { Say("Analyse abgebrochen."); return false; }
        catch (Exception e) { if (e is not VideoException) CrashLog.Write(e); Message("Analyse fehlgeschlagen", e.Message); return false; }
        finally { _analysing = null; ShowAnalysis(); }
    }

    async void FindSharpest()
    {
        if (_s is not { } s) return;
        int from, to;
        if (s.HasRange) (from, to) = s.Range;
        else if (s.Analysis != null) { from = s.PreviousCut(s.Frame + 1); int n = s.NextCut(s.Frame); to = n > s.Frame && n < s.Count - 1 ? n - 1 : s.Count - 1; }
        // Ohne Analyse sind die Szenen unbekannt, dann zählen zwei Sekunden um die aktuelle Stelle.
        else { double t = s.Index.Time(s.Frame); from = s.Index.AtTime(t - 1); to = s.Index.AtTime(t + 1); }
        var a = s.Analysis;
        if (a == null || !a.IsComplete(from, to)) { a = new Analysis(s.Count); if (!await RunAnalysis(s, a, from, to)) return; }
        if (_s != s) return;
        int best = a.Sharpest(from, to);
        Go(best);
        Say($"Schärfstes Bild zwischen Frame {Drawing.Number(from)} und {Drawing.Number(to)}: Frame {Drawing.Number(best)}. Mit M markieren.");
    }

    // ---------- Zuschnitt

    static readonly double[] Ratios = [0, 0, -1, 16 / 9.0, 9 / 16.0, 4 / 3.0, 4 / 5.0, 1];

    void ApplyCropKind()
    {
        if (_updating || _s is not { } s) return;
        int k = CropKind.SelectedIndex;
        double w = s.Info.Width, h = s.Info.Height, r = Ratios[k] < 0 ? w / h : Ratios[k];
        View.CropAspect = r;
        if (k == 0) s.Crop = null;
        else if (r == 0) s.Crop ??= new CropRect((int)(w * .1), (int)(h * .1), (int)(w * .8), (int)(h * .8));
        else
        {
            double cw = Math.Min(w, h * r), ch = cw / r;
            if (k == 2) { cw *= .8; ch *= .8; }
            s.Crop = new CropRect((int)((w - cw) / 2), (int)((h - ch) / 2), (int)Math.Round(cw), (int)Math.Round(ch)).Clamp((int)w, (int)h);
        }
        if (k > 0) PSingle.IsChecked = true;
        ShowCrop(); UpdateExport();
    }

    void ShowCrop()
    {
        View.Crop = _s?.Crop;
        CropFields.IsVisible = _s?.Crop != null;
        if (_s?.Crop is { } c) { CX.Text = c.X.ToString(); CY.Text = c.Y.ToString(); CW.Text = c.Width.ToString(); CH.Text = c.Height.ToString(); }
    }

    void CropTyped()
    {
        if (_s is not { Crop: { } c } s) return;
        int V(TextBox b, int old) => int.TryParse(b.Text, out int v) ? v : old;
        var next = new CropRect(V(CX, c.X), V(CY, c.Y), V(CW, c.Width), V(CH, c.Height)).Clamp(s.Info.Width, s.Info.Height);
        if (next != c && View.CropAspect > 0) { _updating = true; CropKind.SelectedIndex = 1; _updating = false; View.CropAspect = 0; }
        s.Crop = next; ShowCrop(); UpdateExport();
    }

    // ---------- Export

    static int Int(TextBox b, int fallback, int min, int max) => int.TryParse(b.Text?.Trim(), out int v) ? Math.Clamp(v, min, max) : fallback;

    internal ExportOptions? BuildExport()
    {
        if (_s is not { } s) return null;
        var format = (ExportFormat)EFormat.SelectedIndex;
        bool movie = format is ExportFormat.Gif or ExportFormat.Mp4;
        IReadOnlyList<int> frames = EWhat.SelectedIndex switch
        {
            0 => [.. s.Marks],
            1 => [s.Frame],
            2 => s.HasRange ? Pick(s.Range.From, s.Range.To) : [],
            3 => Pick(0, s.Count - 1),
            _ => s.Analysis == null ? [] : s.SceneStarts,
        };
        int nth = movie ? 1 : Int(ENth, 1, 1, int.MaxValue);
        if (nth > 1) frames = [.. Enumerable.Range(0, (frames.Count + nth - 1) / nth).Select(i => frames[i * nth])];
        double fps = double.TryParse(EFps.Text?.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture, out double v) ? Math.Clamp(v, 1, 240) : format == ExportFormat.Gif ? 15 : 0;
        int width = Int(EWidth, 0, 0, 16384);
        // GIFs in voller Größe werden riesig, daher ohne Angabe höchstens 640 Pixel breit.
        if (width == 0 && format == ExportFormat.Gif) width = Math.Min(640, s.Crop?.Width ?? s.Info.Width);
        return new ExportOptions
        {
            Frames = frames, Folder = _exportFolder, Format = format, Pattern = EName.Text ?? "", Crop = s.Crop,
            JpgQuality = Int(EQuality, 92, 1, 100), Width = width,
            Fps = fps, Audio = EAudio.IsChecked == true,
        };

        IReadOnlyList<int> Pick(int a, int b) => s.HideDuplicates && s.Duplicates != null
            ? [.. s.VisibleFrames.SkipWhile(f => f < a).TakeWhile(f => f <= b)] : [.. Enumerable.Range(a, b - a + 1)];
    }

    void UpdateExport()
    {
        if (_updating) return;
        var format = (ExportFormat)EFormat.SelectedIndex;
        bool movie = format is ExportFormat.Gif or ExportFormat.Mp4;
        RNth.IsVisible = !movie; RQuality.IsVisible = format == ExportFormat.Jpg; RFps.IsVisible = movie; EAudio.IsVisible = format == ExportFormat.Mp4 && _s?.Info.HasAudio == true;
        EFps.PlaceholderText = format == ExportFormat.Gif ? "15" : "wie im Video";
        EWidth.PlaceholderText = format == ExportFormat.Gif ? "höchstens 640" : "Original";
        if (_export != null) return;
        BCopy.IsEnabled = _s != null;
        BExport.IsEnabled = false;
        BExport.Content = "Exportieren";
        if (_s is not { } s || BuildExport() is not { } o) { EInfo.Text = ""; ENameHint.Text = ""; return; }
        int n = o.Frames.Count;
        ENameHint.Text = NamePattern.Build(o.Pattern, s.Path, n > 0 ? o.Frames[0] : s.Frame, s.Count, s.Index.Time(n > 0 ? o.Frames[0] : s.Frame), 1) + (format switch { ExportFormat.Png => ".png", ExportFormat.Jpg => ".jpg", ExportFormat.Gif => ".gif", _ => ".mp4" });
        if (n == 0)
        {
            EInfo.Text = EWhat.SelectedIndex switch
            {
                0 => "Noch nichts markiert. Drück M auf den Frames, die du haben willst.",
                2 => "Setz mit I und O einen Bereich.",
                _ => "Für Szenen erst das Video analysieren.",
            };
            return;
        }
        var (w, h) = Exporter.OutputSize(s.Info, o);
        if (movie)
        {
            double seconds = s.Index.Time(o.Frames[^1]) + s.Index.FrameDuration(o.Frames[^1]) - s.Index.Time(o.Frames[0]);
            bool solid = o.Frames[^1] - o.Frames[0] == n - 1;
            EInfo.Text = solid ? $"{seconds.ToString("0.0", Drawing.De)} s, {w}×{h}" : $"{n.ToString("N0", Drawing.De)} einzelne Bilder hintereinander, {w}×{h}";
            if (format == ExportFormat.Gif && seconds > 15 && solid) EInfo.Text += ". Das GIF wird sehr groß, kürzer oder kleiner ist besser.";
            BExport.Content = format == ExportFormat.Gif ? "GIF exportieren" : "Clip exportieren";
        }
        else
        {
            EInfo.Text = $"{(n == 1 ? "1 Bild" : n.ToString("N0", Drawing.De) + " Bilder")}, {w}×{h}";
            BExport.Content = n == 1 ? "1 Bild exportieren" : $"{n.ToString("N0", Drawing.De)} Bilder exportieren";
        }
        BExport.IsEnabled = true;
    }

    async void StartExport()
    {
        if (_export != null) { _export.Cancel(); return; }
        if (!BExport.IsEnabled || BuildExport() is not { } o) return;
        await Export(o);
    }

    internal async Task<ExportResult?> Export(ExportOptions o)
    {
        if (_s is not { } s) return null;
        using var cts = _export = new CancellationTokenSource();
        EBar.IsVisible = true; EBar.Value = 0; BReveal.IsVisible = false;
        BExport.Content = "Abbrechen"; BExport.Classes.Remove("main"); BExport.IsEnabled = true;
        string? done = null;
        try
        {
            var progress = new Progress<double>(p => { if (_export == cts) { EBar.Value = p; EInfo.Text = $"Export läuft, {p * 100:0} %"; } });
            // Eigener Decoder: Das Video darf währenddessen gewechselt oder geschlossen werden.
            var r = await Task.Run(async () => { using var src = s.Source.Fork(1); return await Exporter.RunAsync(src, o, progress, cts.Token); });
            done = r.Written == 1 ? "Gespeichert: " + Path.GetFileName(r.FirstFile) : $"{r.Written.ToString("N0", Drawing.De)} Bilder gespeichert";
            if (r.Skipped > 0) done += $", {r.Skipped.ToString("N0", Drawing.De)} beschädigte übersprungen";
            _revealed = r.FirstFile;
            return r;
        }
        catch (OperationCanceledException) { done = "Export abgebrochen. Schon gespeicherte Bilder bleiben im Ordner."; return null; }
        catch (Exception e) { if (e is not VideoException) CrashLog.Write(e); Message("Export fehlgeschlagen", e.Message); return null; }
        finally
        {
            _export = null;
            EBar.IsVisible = false; BExport.Classes.Add("main");
            UpdateExport();
            if (done != null) { EInfo.Text = done; BReveal.IsVisible = _revealed != ""; }
        }
    }

    string _revealed = "";

    void Reveal()
    {
        try
        {
            if (OperatingSystem.IsWindows() && File.Exists(_revealed)) Process.Start("explorer.exe", $"/select,\"{_revealed}\"");
            else Process.Start(new ProcessStartInfo(_exportFolder) { UseShellExecute = true });
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { Say("Der Ordner lässt sich nicht öffnen: " + _exportFolder); }
    }

    void SetFolder(string path)
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) is { Length: > 0 } p ? p : Path.GetTempPath(), "Kadr");
        _exportFolder = path;
        EFolder.Text = path;
        ToolTip.SetTip(BFolder, path);
    }

    async void PickFolder()
    {
        var f = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Ordner für den Export" });
        if (f.FirstOrDefault()?.TryGetLocalPath() is { } p) { SetFolder(p); UpdateExport(); }
    }

    /// <summary>Passt das Fenster samt Titelleiste nicht auf den Bildschirm, startet es maximiert.</summary>
    void FitScreen()
    {
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary ?? Screens.All.FirstOrDefault()) is not { } screen) return;
        double w = screen.WorkingArea.Width / screen.Scaling, h = screen.WorkingArea.Height / screen.Scaling - 40;
        if (w >= Width && h >= Height) return;
        Width = Math.Max(MinWidth, Math.Min(Width, w * 0.94));
        Height = Math.Max(MinHeight, Math.Min(Height, h * 0.94));
        Position = new PixelPoint(screen.WorkingArea.X + (int)((w - Width) / 2 * screen.Scaling), screen.WorkingArea.Y + (int)((h - Height) / 2 * screen.Scaling));
        WindowState = WindowState.Maximized;
    }

    void Copy() => _ = CopyFrame();

    internal async Task CopyFrame()
    {
        if (_s is not { } s || Clipboard is not { } clip) return;
        int f = s.Frame;
        try
        {
            var o = BuildExport()!;
            var bmp = await Task.Run(() =>
            {
                using var d = s.Source.Fork(0); using var c = new Converter(s.Info); using var x = d.Get(f);
                return x == null ? null : Drawing.ToBitmap(Exporter.Shape(c.Convert(x), s.Info, o));
            });
            if (bmp == null) { Say("Dieser Frame lässt sich nicht lesen."); return; }
            await clip.SetBitmapAsync(bmp);
            // Unter Windows bleibt das Bild so auch nach dem Schließen in der Zwischenablage.
            if (OperatingSystem.IsWindows()) await clip.FlushAsync();
            Say($"Frame {Drawing.Number(f)} liegt in der Zwischenablage.");
        }
        catch (Exception e) { CrashLog.Write(e); Say("Kopieren hat nicht geklappt: " + e.Message); }
    }

    // ---------- Tastatur und Hilfe

    void FocusTime() { TimeBox.Focus(); TimeBox.SelectAll(); }

    void OnKey(object? sender, KeyEventArgs e)
    {
        if (Overlay.IsVisible) { if (e.Key is Key.Escape or Key.Enter) { Overlay.IsVisible = false; e.Handled = true; } return; }
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control), shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (FocusManager?.GetFocusedElement() is TextBox box)
        {
            if (e.Key == Key.Escape) { ShowPosition(); View.Focus(); e.Handled = true; }
            if (!ctrl || e.Key is Key.C or Key.Z or Key.Y or Key.Left or Key.Right) return;
        }
        if (FocusManager?.GetFocusedElement() is ComboBox or ComboBoxItem or MenuItem or Slider && !ctrl && e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.Enter or Key.Space) return;
        // Leertaste auf einem fokussierten Knopf löst den Knopf aus, wie überall in Windows.
        if (e.Key == Key.Space && FocusManager?.GetFocusedElement() is Button or CheckBox or RadioButton) return;
        Action? a = (e.Key, ctrl, shift) switch
        {
            (Key.O, true, _) => Pick, (Key.W, true, _) => CloseCurrent, (Key.E, true, _) => StartExport,
            (Key.Z, true, false) => () => { if (_s?.Undo() == true) MarksChanged(); },
            (Key.Y, true, _) or (Key.Z, true, true) => () => { if (_s?.Redo() == true) MarksChanged(); },
            (Key.C, true, _) => Copy, (Key.G, true, _) => FocusTime,
            (Key.D1 or Key.NumPad1, true, _) => () => View.SetZoom(1),
            (Key.Left, false, false) when GridHost.IsVisible => () => Tiles.Navigate(e.Key),
            (Key.Right, false, false) when GridHost.IsVisible => () => Tiles.Navigate(e.Key),
            (Key.Up or Key.Down or Key.PageUp or Key.PageDown, false, false) when GridHost.IsVisible => () => Tiles.Navigate(e.Key),
            (Key.Left, false, false) => () => StepBy(-1), (Key.Right, false, false) => () => StepBy(1),
            (Key.Left, false, true) => () => StepBy(-10), (Key.Right, false, true) => () => StepBy(10),
            (Key.Left, true, _) => () => { Play(0); if (_s is { } s) Go(s.Index.PreviousKey(s.Frame)); },
            (Key.Right, true, _) => () => { Play(0); if (_s is { } s) Go(s.Index.NextKey(s.Frame)); },
            (Key.PageUp, false, _) => () => JumpCut(-1), (Key.PageDown, false, _) => () => JumpCut(1),
            (Key.Home, _, _) => () => { Play(0); Go(0); }, (Key.End, _, _) => () => { Play(0); Go((_s?.Count ?? 1) - 1); },
            (Key.Space, false, _) => () => Play(_speed == 0 ? 1 : 0),
            (Key.L, false, _) => () => Play(_speed <= 0 ? 1 : Math.Min(8, _speed * 2)),
            (Key.J, false, _) => () => Play(_speed >= 0 ? -1 : Math.Max(-8, _speed * 2)),
            (Key.K, false, _) => () => Play(0),
            (Key.M, false, _) => Mark, (Key.V, false, _) => Pin,
            (Key.I, false, _) => () => SetRange(true), (Key.O, false, _) => () => SetRange(false), (Key.X, false, _) => ClearRange,
            (Key.F, false, _) => () => View.SetZoom(0),
            (Key.OemPlus or Key.Add, true, _) => () => View.ZoomBy(1.5), (Key.OemMinus or Key.Subtract, true, _) => () => View.ZoomBy(1 / 1.5),
            (Key.OemPlus or Key.Add, false, _) => () => Line.Zoom(0.6), (Key.OemMinus or Key.Subtract, false, _) => () => Line.Zoom(1 / 0.6),
            (Key.F1, _, _) => ShowKeys, (Key.F2, _, _) => () => PSingle.IsChecked = true, (Key.F3, _, _) => () => PGrid.IsChecked = true, (Key.F4, _, _) => () => PCompare.IsChecked = true,
            _ => null,
        };
        if (a == null) return;
        a();
        e.Handled = true;
    }

    void ShowKeys() => Message("Tastenkürzel", """
        ← →   ein Frame,   mit Umschalt 10 Frames
        Strg+← →   zum nächsten Keyframe
        Bild auf / ab   zum nächsten Schnitt
        Leertaste   abspielen,   J K L   rückwärts, Pause, vorwärts (mehrfach drücken für schneller)
        M   Frame markieren,   I und O   Bereich setzen,   X   Bereich aufheben
        V   Frame als Vergleich A festhalten
        F   Bild einpassen,   Strg+1   100 %,   Mausrad   zoomen
        + und −   Timeline zoomen,   Strg+Mausrad   dort zoomen, wo der Mauszeiger steht
        Strg+G   zu Zeit oder Framenummer springen
        Strg+C   Frame kopieren,   Strg+E   exportieren
        F2 F3 F4   Einzelbild, Raster, Vergleich
        """);

    void ShowAbout() => Message("Kadr " + typeof(App).Assembly.GetName().Version!.ToString(3), """
        Jeden Frame eines Videos ansehen und exportieren.

        Diese Software nutzt Bibliotheken des FFmpeg-Projekts unter der LGPLv3, außerdem Avalonia, SkiaSharp (MIT) und FFmpeg.AutoGen (LGPL). Die Lizenztexte liegen im Programmordner.
        """);
}
