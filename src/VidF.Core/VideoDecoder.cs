using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace VidF.Core;

public sealed record VideoInfo(string Path, string Codec, int CodedWidth, int CodedHeight, int Width, int Height,
    int Rotation, bool IsHdr, int BitDepth, bool HasAudio, long FileSize);

/// <summary>Ein decodierter Frame, noch im Farbformat des Videos. Speicher gehört FFmpeg und wird mit Dispose frei.</summary>
public sealed unsafe class DecodedFrame : IDisposable
{
    AVFrame* _f;
    public int Index { get; }
    public long Bytes { get; }
    internal AVFrame* Ptr => _f != null ? _f : throw new ObjectDisposedException(nameof(DecodedFrame));

    internal DecodedFrame(int index, AVFrame* source)
    {
        Index = index;
        _f = ffmpeg.av_frame_clone(source);
        if (_f == null) throw new OutOfMemoryException();
        for (uint i = 0; i < 8; i++)
            if (_f->buf[i] != null) Bytes += (long)_f->buf[i]->size;
    }

    public DecodedFrame Clone() => new(Index, Ptr);

    public void Dispose()
    {
        Free();
        GC.SuppressFinalize(this);
    }

    void Free()
    {
        if (_f == null) return;
        var f = _f; _f = null;
        ffmpeg.av_frame_free(&f);
    }

    ~DecodedFrame() => Free();
}

/// <summary>
/// Öffnet ein Video und liefert Frames nach Nummer. Nicht threadsicher: ein Thread pro Instanz.
/// </summary>
public sealed unsafe class VideoDecoder : IDisposable
{
    AVFormatContext* _fmt;
    AVCodecContext* _dec;
    AVPacket* _pkt;
    AVFrame* _frame;
    readonly int _stream;
    readonly int _threads;
    /// <summary>
    /// AVI und Rohdaten kennen oft keine Anzeigezeiten. Dann steht hier für jedes Paket der Datei,
    /// das wievielte Bild es in Anzeigereihenfolge ist, und die Pakete bekommen passende Zeiten.
    /// </summary>
    int[]? _display;
    int[] _sizes = [], _keyPackets = [];
    int _packetNumber;
    bool _draining, _eof;
    int _dropBefore;

    public FrameIndex Index { get; private set; } = null!;
    public VideoInfo Info { get; }

    /// <summary>Frame, der zuletzt geliefert wurde, oder -1 direkt nach dem Öffnen.</summary>
    public int Position { get; private set; } = -1;

    VideoDecoder(string path, int threads)
    {
        FF.Init();
        _threads = threads;
        try
        {
            OpenInput(path);
            AVCodec* codec = null;
            _stream = ffmpeg.av_find_best_stream(_fmt, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, &codec, 0);
            if (_stream < 0) throw new VideoException("In der Datei steckt kein Videobild.");
            if (codec == null) throw new VideoException("Dieses Videoformat kann nicht decodiert werden.");
            OpenCodec(codec);
            Info = ReadInfo(path);
            _pkt = ffmpeg.av_packet_alloc();
            _frame = ffmpeg.av_frame_alloc();
        }
        catch { Dispose(); throw; }
    }

    /// <summary>Öffnet das Video und baut das Verzeichnis auf.</summary>
    public static VideoDecoder Open(string path, int threads = 0, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!File.Exists(path)) throw new VideoException("Die Datei wurde nicht gefunden.");
        var d = new VideoDecoder(path, threads);
        try
        {
            if (!d.BuildIndex(false, progress, ct))
            {
                d.Reopen();
                d.BuildIndex(true, progress, ct);
            }
            d.Reopen();
            return d;
        }
        catch { d.Dispose(); throw; }
    }

    /// <summary>Zweiter Decoder für dasselbe Video, ohne das Verzeichnis neu zu lesen.</summary>
    public VideoDecoder Fork(int threads) => new(Info.Path, threads) { Index = Index, _display = _display, _sizes = _sizes, _keyPackets = _keyPackets };

    void OpenInput(string path)
    {
        var fmt = ffmpeg.avformat_alloc_context();
        int r = ffmpeg.avformat_open_input(&fmt, path, null, null);
        if (r < 0) throw new VideoException($"Die Datei lässt sich nicht als Video öffnen ({FF.Error(r)}).");
        _fmt = fmt;
        FF.Check(ffmpeg.avformat_find_stream_info(_fmt, null), "Videodaten nicht lesbar");
    }

    void OpenCodec(AVCodec* codec)
    {
        // Nur das Videobild lesen, Ton und Untertitel überspringen.
        SkipOtherStreams();
        _dec = ffmpeg.avcodec_alloc_context3(codec);
        FF.Check(ffmpeg.avcodec_parameters_to_context(_dec, _fmt->streams[_stream]->codecpar), "Decoder");
        _dec->pkt_timebase = _fmt->streams[_stream]->time_base;
        _dec->thread_count = _threads > 0 ? _threads : Math.Min(Environment.ProcessorCount, 12);
        _dec->thread_type = ffmpeg.FF_THREAD_FRAME | ffmpeg.FF_THREAD_SLICE;
        FF.Check(ffmpeg.avcodec_open2(_dec, codec, null), "Decoder startet nicht");
    }

    VideoInfo ReadInfo(string path)
    {
        var st = _fmt->streams[_stream];
        var par = st->codecpar;
        int rotation = 0;
        for (int i = 0; i < par->nb_coded_side_data; i++)
            if (par->coded_side_data[i].type == AVPacketSideDataType.AV_PKT_DATA_DISPLAYMATRIX)
            {
                double deg = -ffmpeg.av_display_rotation_get(*(int_array9*)par->coded_side_data[i].data);
                if (!double.IsNaN(deg)) rotation = (((int)Math.Round(deg / 90) * 90) % 360 + 360) % 360;
            }
        if (par->width <= 0 || par->height <= 0) throw new VideoException("Das Video hat keine gültige Bildgröße.");
        var sar = ffmpeg.av_guess_sample_aspect_ratio(_fmt, st, null);
        int w = par->width, h = par->height;
        if (sar.num > 0 && sar.den > 0 && sar.num != sar.den)
            w = Math.Clamp((int)Math.Round((double)w * sar.num / sar.den), 1, 32768);
        if (rotation is 90 or 270) (w, h) = (h, w);
        var desc = ffmpeg.av_pix_fmt_desc_get((AVPixelFormat)par->format);
        bool hdr = par->color_trc is AVColorTransferCharacteristic.AVCOL_TRC_SMPTE2084 or AVColorTransferCharacteristic.AVCOL_TRC_ARIB_STD_B67;
        bool audio = false;
        for (int i = 0; i < _fmt->nb_streams; i++)
            audio |= _fmt->streams[i]->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_AUDIO;
        return new VideoInfo(path, ffmpeg.avcodec_get_name(par->codec_id), par->width, par->height, w, h, rotation, hdr,
            desc != null ? desc->comp[0].depth : 8, audio, new FileInfo(path).Length);
    }

    /// <summary>Liest alle Pakete einmal. Fehlen Anzeigezeiten, kommt false und es braucht einen Lauf mit order.</summary>
    bool BuildIndex(bool order, IProgress<double>? progress, CancellationToken ct)
    {
        var pts = new List<long>(1 << 14);
        var keyPts = new List<long>();
        var dts = new List<long>(1 << 14);
        var keyNumbers = new List<int>();
        var types = new List<AVPictureType>();
        var pictures = new List<int>();
        var sizes = new List<int>();
        var parser = order ? ffmpeg.av_parser_init((int)_dec->codec_id) : null;
        long size = Math.Max(1, Info.FileSize), lastDur = 0;
        int n = 0, noDts = 0;
        while (true)
        {
            if ((++n & 1023) == 0)
            {
                ct.ThrowIfCancellationRequested();
                if (_fmt->pb != null) progress?.Report(Math.Clamp(_fmt->pb->pos / (double)size, 0, 1));
            }
            int r = ffmpeg.av_read_frame(_fmt, _pkt);
            // Abgeschnittene Dateien: alles bis zur Bruchstelle bleibt nutzbar.
            if (r < 0) break;
            try
            {
                if (_pkt->stream_index != _stream || _pkt->size == 0) continue;
                if ((_pkt->flags & ffmpeg.AV_PKT_FLAG_DISCARD) != 0) continue;
                bool key = (_pkt->flags & ffmpeg.AV_PKT_FLAG_KEY) != 0;
                if (key) keyNumbers.Add(dts.Count);
                dts.Add(_pkt->dts);
                sizes.Add(_pkt->size);
                if (order) Parse(parser, types, pictures);
                else if (_pkt->pts == ffmpeg.AV_NOPTS_VALUE) return false;
                if (_pkt->dts == ffmpeg.AV_NOPTS_VALUE) noDts++;
                if (_pkt->duration > 0) lastDur = _pkt->duration;
                if (_pkt->pts == ffmpeg.AV_NOPTS_VALUE) continue;
                pts.Add(_pkt->pts);
                if (key) keyPts.Add(_pkt->pts);
            }
            finally { ffmpeg.av_packet_unref(_pkt); }
        }
        if (parser != null) ffmpeg.av_parser_close(parser);
        if (dts.Count == 0) throw new VideoException("Das Video enthält keine lesbaren Bilder.");
        double tb = ffmpeg.av_q2d(_fmt->streams[_stream]->time_base);
        if (order && (noDts == 0 || pts.Count == 0))
        {
            _display = DisplayOrder(types, pictures);
            _sizes = [.. sizes];
            _keyPackets = [.. keyNumbers];
            bool rising = noDts == 0;
            for (int i = 1; rising && i < dts.Count; i++) rising = dts[i] > dts[i - 1];
            if (rising) Index = new FrameIndex([.. dts], [.. keyNumbers.Select(k => _display[k]).Order()], tb, (lastDur > 0 ? lastDur : 1) * tb);
            else
            {
                double rate = ffmpeg.av_q2d(ffmpeg.av_guess_frame_rate(_fmt, _fmt->streams[_stream], null));
                if (!(rate > 0)) rate = 25;
                // Ohne jede Zeitangabe gibt es keine Sprungziele: Der einzige sichere Start ist der Anfang.
                Index = new FrameIndex([.. Enumerable.Range(0, dts.Count).Select(i => (long)i)], [0], 1 / rate, 1 / rate);
            }
            return true;
        }
        var arr = pts.ToArray();
        Array.Sort(arr);
        int m = 1;
        for (int i = 1; i < arr.Length; i++) if (arr[i] != arr[m - 1]) arr[m++] = arr[i];
        Array.Resize(ref arr, m);
        var keys = keyPts.Select(k => Array.BinarySearch(arr, k)).Distinct().Order().ToArray();
        double dur = lastDur > 0 ? lastDur * tb : m > 1 ? (arr[^1] - arr[0]) * tb / (m - 1) : 1 / 25.0;
        Index = new FrameIndex(arr, keys, tb, dur);
        return true;
    }

    /// <summary>
    /// Welches Paket ist das nach einem Sprung? Die Zeit ist bei MPEG-Dateien nur geschätzt und das erste Paket
    /// oft angeschnitten. Verlässlich ist erst ein Keyframe, dessen Größe zu einem bekannten in der Nähe passt.
    /// Liefert -1, wenn das Paket nicht sicher zuzuordnen ist.
    /// </summary>
    int Locate()
    {
        if ((_pkt->flags & ffmpeg.AV_PKT_FLAG_KEY) == 0) return -1;
        int guess = _pkt->dts == ffmpeg.AV_NOPTS_VALUE ? 0 : Index.AtPts(_pkt->dts), best = -1;
        foreach (int k in _keyPackets)
            if (_sizes[k] == _pkt->size && (best < 0 || Math.Abs(k - guess) < Math.Abs(best - guess))) best = k;
        return best;
    }

    void Parse(AVCodecParserContext* parser, List<AVPictureType> types, List<int> pictures)
    {
        if (parser == null) { types.Add(AVPictureType.AV_PICTURE_TYPE_NONE); pictures.Add(0); return; }
        parser->flags |= ffmpeg.PARSER_FLAG_COMPLETE_FRAMES;
        byte* data; int size;
        ffmpeg.av_parser_parse2(parser, _dec, &data, &size, _pkt->data, _pkt->size, _pkt->pts, _pkt->dts, _pkt->pos);
        types.Add((AVPictureType)parser->pict_type);
        pictures.Add(parser->output_picture_number);
    }

    /// <summary>Anzeigeplatz jedes Pakets. B-Bilder liegen in der Datei hinter dem Bild, vor dem sie gezeigt werden.</summary>
    int[] DisplayOrder(List<AVPictureType> types, List<int> pictures)
    {
        int n = types.Count;
        var order = Enumerable.Range(0, n).ToArray();
        if (_dec->codec_id is AVCodecID.AV_CODEC_ID_H264 or AVCodecID.AV_CODEC_ID_HEVC)
        {
            // Die Bildnummer zählt ab jedem unabhängigen Startbild neu.
            for (int a = 0; a < n;)
            {
                int b = a + 1;
                while (b < n && !(types[b] == AVPictureType.AV_PICTURE_TYPE_I && pictures[b] == 0)) b++;
                var sorted = Enumerable.Range(a, b - a).OrderBy(i => pictures[i]).ToArray();
                sorted.CopyTo(order, a);
                a = b;
            }
        }
        else
        {
            for (int i = 0; i < n; i++)
            {
                if (types[order[i]] == AVPictureType.AV_PICTURE_TYPE_B) continue;
                while (i + 1 < n && types[order[i + 1]] == AVPictureType.AV_PICTURE_TYPE_B)
                {
                    (order[i], order[i + 1]) = (order[i + 1], order[i]);
                    i++;
                }
            }
        }
        var place = new int[n];
        for (int i = 0; i < n; i++) place[order[i]] = i;
        return place;
    }

    /// <summary>Zurück an den Anfang durch neues Öffnen. Klappt auch bei Dateien ohne Sprungfunktion.</summary>
    void Reopen()
    {
        var fmt = _fmt; _fmt = null;
        ffmpeg.avformat_close_input(&fmt);
        OpenInput(Info.Path);
        SkipOtherStreams();
        ResetDecoder(0);
        _packetNumber = 0;
    }

    void SkipOtherStreams()
    {
        for (int i = 0; i < _fmt->nb_streams; i++)
            if (i != _stream) _fmt->streams[i]->discard = AVDiscard.AVDISCARD_ALL;
    }

    void ResetDecoder(int dropBefore)
    {
        ffmpeg.avcodec_flush_buffers(_dec);
        _draining = _eof = false;
        _dropBefore = dropBefore;
        _packetNumber = -1;
        Position = -1;
    }

    /// <summary>
    /// Liefert den nächsten Frame in Anzeigereihenfolge oder null am Ende. Der Aufrufer gibt ihn frei.
    /// </summary>
    public DecodedFrame? Next(CancellationToken ct = default)
    {
        while (!_eof)
        {
            ct.ThrowIfCancellationRequested();
            int r = ffmpeg.avcodec_receive_frame(_dec, _frame);
            if (r == 0)
            {
                try
                {
                    long ts = _frame->best_effort_timestamp;
                    int i = ts == ffmpeg.AV_NOPTS_VALUE ? Position + 1 : Index.Find(ts);
                    if (i < 0 || i >= Index.Count || i < _dropBefore) continue;
                    Position = i;
                    return new DecodedFrame(i, _frame);
                }
                finally { ffmpeg.av_frame_unref(_frame); }
            }
            if (r == ffmpeg.AVERROR_EOF) { _eof = true; break; }
            if (_draining && r != ffmpeg.AVERROR(ffmpeg.EAGAIN)) { _eof = true; break; }
            Feed();
        }
        return null;
    }

    void Feed()
    {
        while (true)
        {
            int r = ffmpeg.av_read_frame(_fmt, _pkt);
            if (r < 0)
            {
                ffmpeg.avcodec_send_packet(_dec, null);
                _draining = true;
                return;
            }
            bool mine = _pkt->stream_index == _stream;
            // Beschädigte Pakete lehnt der Decoder ab: überspringen statt abbrechen.
            if (mine && _display != null && _pkt->size > 0)
            {
                if (_packetNumber < 0 && (_packetNumber = Locate()) < 0)
                {
                    ffmpeg.av_packet_unref(_pkt);
                    continue;
                }
                if (_packetNumber < _display.Length) _pkt->pts = Index.Pts(_display[_packetNumber++]);
            }
            if (mine) ffmpeg.avcodec_send_packet(_dec, _pkt);
            ffmpeg.av_packet_unref(_pkt);
            if (mine) return;
        }
    }

    /// <summary>Lohnt es sich, einfach weiter zu decodieren, statt zu springen?</summary>
    public bool CanReachForward(int frame) =>
        Position >= 0 && !_eof && frame > Position && Index.KeyAtOrBefore(frame) <= Position + 1;

    /// <summary>
    /// Stellt den Decoder so ein, dass Next() spätestens mit dem gewünschten Frame weitermacht.
    /// Liefert den ersten decodierten Frame. Trifft ein ungenauer Sprung dahinter, geht es weiter vorn neu los.
    /// </summary>
    public DecodedFrame? SeekBefore(int frame, CancellationToken ct = default)
    {
        int slot = Math.Max(0, Index.KeySlot(frame));
        for (int step = 1; slot > 0; slot -= step, step *= 2)
        {
            int key = Index.Keys[slot];
            if (ffmpeg.av_seek_frame(_fmt, _stream, Index.Pts(key), ffmpeg.AVSEEK_FLAG_BACKWARD) < 0) continue;
            ResetDecoder(key);
            var first = Next(ct);
            if (first != null && first.Index <= frame) return first;
            first?.Dispose();
        }
        Reopen();
        return Next(ct);
    }

    /// <summary>Holt genau diesen Frame. Ist er im Video kaputt, kommt der nächste lesbare, sonst null.</summary>
    public DecodedFrame? Get(int frame, CancellationToken ct = default)
    {
        var f = CanReachForward(frame) ? Next(ct) : SeekBefore(frame, ct);
        while (f != null && f.Index < frame)
        {
            f.Dispose();
            f = Next(ct);
        }
        return f;
    }

    public void Dispose()
    {
        if (_frame != null) { var f = _frame; _frame = null; ffmpeg.av_frame_free(&f); }
        if (_pkt != null) { var p = _pkt; _pkt = null; ffmpeg.av_packet_free(&p); }
        if (_dec != null) { var c = _dec; _dec = null; ffmpeg.avcodec_free_context(&c); }
        if (_fmt != null) { var c = _fmt; _fmt = null; ffmpeg.avformat_close_input(&c); }
        GC.SuppressFinalize(this);
    }
}
