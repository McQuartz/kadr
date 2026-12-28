using System.Buffers;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace VidF.Core;

/// <summary>Fertiges Bild mit 4 Byte pro Pixel (BGRA, deckend).</summary>
public sealed class PixelImage(int width, int height)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public int Stride => Width * 4;
    public byte[] Data { get; } = GC.AllocateUninitializedArray<byte>(checked(width * height * 4));

    /// <summary>Dreht im Uhrzeigersinn um 90, 180 oder 270 Grad.</summary>
    public PixelImage Rotate(int degrees)
    {
        if (degrees == 0) return this;
        bool swap = degrees is 90 or 270;
        var dst = new PixelImage(swap ? Height : Width, swap ? Width : Height);
        int w = Width, h = Height, dw = dst.Width;
        Parallel.For(0, (h + 63) / 64, block =>
        {
            var s = MemoryMarshal.Cast<byte, uint>(Data.AsSpan());
            var d = MemoryMarshal.Cast<byte, uint>(dst.Data.AsSpan());
            for (int y = block * 64; y < Math.Min(h, block * 64 + 64); y++)
                for (int x = 0; x < w; x++)
                {
                    int i = degrees switch
                    {
                        90 => x * dw + (h - 1 - y),
                        180 => (h - 1 - y) * dw + (w - 1 - x),
                        _ => (w - 1 - x) * dw + y,
                    };
                    d[i] = s[y * w + x];
                }
        });
        return dst;
    }

    public PixelImage Crop(CropRect c)
    {
        c = c.Clamp(Width, Height);
        if (c.X == 0 && c.Y == 0 && c.Width == Width && c.Height == Height) return this;
        var dst = new PixelImage(c.Width, c.Height);
        for (int y = 0; y < c.Height; y++)
            Data.AsSpan((c.Y + y) * Stride + c.X * 4, dst.Stride).CopyTo(dst.Data.AsSpan(y * dst.Stride));
        return dst;
    }
}

public readonly record struct CropRect(int X, int Y, int Width, int Height)
{
    public CropRect Clamp(int w, int h)
    {
        int x = Math.Clamp(X, 0, w - 1), y = Math.Clamp(Y, 0, h - 1);
        return new(x, y, Math.Clamp(Width, 1, w - x), Math.Clamp(Height, 1, h - y));
    }
}

/// <summary>Wandelt Videofarben in BGRA um, inklusive Drehung, Pixelseitenverhältnis und HDR. Nicht threadsicher.</summary>
public sealed unsafe class Converter(VideoInfo info) : IDisposable
{
    SwsContext* _sdr;
    SwsContext* _hdr;
    HdrToneMap? _tone;

    /// <summary>maxWidth 0 heißt Originalgröße.</summary>
    public PixelImage Convert(DecodedFrame frame, int maxWidth = 0, bool fast = false)
    {
        var f = frame.Ptr;
        bool swap = info.Rotation is 90 or 270;
        int w = swap ? info.Height : info.Width, h = swap ? info.Width : info.Height;
        // Manche Videos wechseln mittendrin die Auflösung. Ausgegeben wird immer die Größe des Videos.
        if (maxWidth > 0 && info.Width > maxWidth)
        {
            double s = maxWidth / (double)info.Width;
            w = Math.Max(1, (int)Math.Round(w * s));
            h = Math.Max(1, (int)Math.Round(h * s));
        }
        var img = new PixelImage(w, h);
        // swscale darf über das Zeilenende hinaus schreiben, daher ein eigener Puffer mit Rand.
        int stride = (w * 4 + 63) & ~63;
        var tmp = (byte*)NativeMemory.AlignedAlloc((nuint)(stride * (h + 1) + 64), 64);
        try
        {
            if (info.IsHdr) ScaleHdr(f, tmp, stride, w, h);
            else ScaleSdr(f, tmp, stride, w, h, fast);
            fixed (byte* d = img.Data)
                for (int y = 0; y < h; y++)
                {
                    var row = new Span<uint>(tmp + (long)y * stride, w);
                    var dst = new Span<uint>(d + (long)y * w * 4, w);
                    row.CopyTo(dst);
                }
        }
        finally { NativeMemory.AlignedFree(tmp); }
        SetOpaque(img.Data);
        return img.Rotate(info.Rotation);
    }

    static void SetOpaque(byte[] data)
    {
        var px = MemoryMarshal.Cast<byte, uint>(data.AsSpan());
        System.Numerics.Tensors.TensorPrimitives.BitwiseOr(px, 0xFF000000u, px);
    }

    void ScaleSdr(AVFrame* f, byte* dst, int stride, int w, int h, bool fast)
    {
        var flags = (int)(fast ? SwsFlags.SWS_FAST_BILINEAR : SwsFlags.SWS_BICUBIC | SwsFlags.SWS_ACCURATE_RND | SwsFlags.SWS_FULL_CHR_H_INT);
        _sdr = ffmpeg.sws_getCachedContext(_sdr, f->width, f->height, (AVPixelFormat)f->format,
            w, h, AVPixelFormat.AV_PIX_FMT_BGRA, flags, null, null, null);
        if (_sdr == null) throw new VideoException("Dieses Farbformat wird nicht unterstützt.");
        // Ohne Angabe gilt wie üblich: HD ist BT.709, kleinere Videos sind BT.601.
        int cs = f->colorspace switch
        {
            AVColorSpace.AVCOL_SPC_BT709 => ffmpeg.SWS_CS_ITU709,
            AVColorSpace.AVCOL_SPC_BT2020_NCL or AVColorSpace.AVCOL_SPC_BT2020_CL => ffmpeg.SWS_CS_BT2020,
            AVColorSpace.AVCOL_SPC_SMPTE170M or AVColorSpace.AVCOL_SPC_BT470BG => ffmpeg.SWS_CS_ITU601,
            AVColorSpace.AVCOL_SPC_SMPTE240M => ffmpeg.SWS_CS_SMPTE240M,
            AVColorSpace.AVCOL_SPC_FCC => ffmpeg.SWS_CS_FCC,
            _ => f->height >= 720 || f->width >= 1280 ? ffmpeg.SWS_CS_ITU709 : ffmpeg.SWS_CS_ITU601,
        };
        var coeff = ffmpeg.sws_getCoefficients(cs);
        var c4 = *(int_array4*)coeff;
        ffmpeg.sws_setColorspaceDetails(_sdr, c4, f->color_range == AVColorRange.AVCOL_RANGE_JPEG ? 1 : 0, c4, 1, 0, 1 << 16, 1 << 16);
        var d = new byte*[] { dst, null, null, null };
        FF.Check(ffmpeg.sws_scale(_sdr, f->data.ToArray(), f->linesize.ToArray(), 0, f->height, d, [stride, 0, 0, 0]), "Farbumwandlung");
    }

    void ScaleHdr(AVFrame* f, byte* dst, int stride, int w, int h)
    {
        _hdr = ffmpeg.sws_getCachedContext(_hdr, f->width, f->height, (AVPixelFormat)f->format,
            w, h, AVPixelFormat.AV_PIX_FMT_RGB48LE, (int)SwsFlags.SWS_BILINEAR, null, null, null);
        if (_hdr == null) throw new VideoException("Dieses Farbformat wird nicht unterstützt.");
        var c4 = *(int_array4*)ffmpeg.sws_getCoefficients(ffmpeg.SWS_CS_BT2020);
        ffmpeg.sws_setColorspaceDetails(_hdr, c4, f->color_range == AVColorRange.AVCOL_RANGE_JPEG ? 1 : 0, c4, 1, 0, 1 << 16, 1 << 16);
        int wide = (w * 6 + 63) & ~63;
        var buf = (byte*)NativeMemory.AlignedAlloc((nuint)((long)wide * (h + 1) + 64), 64);
        try
        {
            FF.Check(ffmpeg.sws_scale(_hdr, f->data.ToArray(), f->linesize.ToArray(), 0, f->height, [buf, null, null, null], [wide, 0, 0, 0]), "HDR-Umwandlung");
            _tone ??= new HdrToneMap(f->color_trc == AVColorTransferCharacteristic.AVCOL_TRC_ARIB_STD_B67);
            var tone = _tone;
            Parallel.For(0, h, y => tone.Row((ushort*)(buf + (long)y * wide), dst + (long)y * stride, w));
        }
        finally { NativeMemory.AlignedFree(buf); }
    }

    public void Dispose()
    {
        if (_sdr != null) { ffmpeg.sws_freeContext(_sdr); _sdr = null; }
        if (_hdr != null) { ffmpeg.sws_freeContext(_hdr); _hdr = null; }
    }
}

/// <summary>
/// HDR (PQ oder HLG, BT.2020) nach sRGB. Normales Weiß liegt nach BT.2408 bei 203 cd/m²,
/// hellere Stellen laufen weich bis 1000 cd/m² aus, statt hart auszubrennen.
/// </summary>
sealed unsafe class HdrToneMap
{
    const float Knee = 0.65f, Peak = 1000f / 203f;
    readonly float[] _toLinear = new float[4096];
    readonly byte[] _toSrgb = new byte[4097];
    readonly bool _hlg;

    public HdrToneMap(bool hlg)
    {
        _hlg = hlg;
        for (int i = 0; i < 4096; i++)
        {
            double e = i / 4095.0;
            if (hlg) _toLinear[i] = (float)(e <= 0.5 ? e * e / 3 : (Math.Exp((e - 0.55991073) / 0.17883277) + 0.28466892) / 12);
            else
            {
                double p = Math.Pow(e, 1 / 78.84375);
                _toLinear[i] = (float)(Math.Pow(Math.Max(p - 0.8359375, 0) / (18.8515625 - 18.6875 * p), 1 / 0.1593017578125) * 10000 / 203);
            }
        }
        for (int i = 0; i <= 4096; i++)
        {
            // Eingang ist die Wurzel des Lichts: so bleiben dunkle Töne fein abgestuft.
            double v = i / 4096.0; v *= v;
            _toSrgb[i] = (byte)Math.Round(255 * (v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055));
        }
    }

    public void Row(ushort* s, byte* d, int w)
    {
        const float a = 1 / ((Peak - Knee) / (1 - Knee) - 1);
        for (int x = 0; x < w; x++, s += 3, d += 4)
        {
            float r = _toLinear[s[0] >> 4], g = _toLinear[s[1] >> 4], b = _toLinear[s[2] >> 4];
            if (_hlg)
            {
                float y = 0.2627f * r + 0.678f * g + 0.0593f * b;
                float k = Peak * MathF.Pow(MathF.Max(y, 1e-6f), 0.2f);
                r *= k; g *= k; b *= k;
            }
            float r7 = MathF.Max(0, 1.6605f * r - 0.5876f * g - 0.0728f * b);
            float g7 = MathF.Max(0, -0.1246f * r + 1.1329f * g - 0.0083f * b);
            float b7 = MathF.Max(0, -0.0182f * r - 0.1006f * g + 1.1187f * b);
            float m = MathF.Max(r7, MathF.Max(g7, b7));
            if (m > Knee)
            {
                float t = MathF.Min(1, (m - Knee) / (Peak - Knee));
                float k = (Knee + (1 - Knee) * t * (1 + a) / (t + a)) / m;
                r7 *= k; g7 *= k; b7 *= k;
            }
            d[0] = Out(b7); d[1] = Out(g7); d[2] = Out(r7); d[3] = 255;
        }
    }

    byte Out(float v) => _toSrgb[(int)(MathF.Sqrt(MathF.Min(v, 1)) * 4096)];
}
