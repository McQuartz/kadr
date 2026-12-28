using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace VidF.Core;

/// <summary>Fehler mit einer Meldung, die man dem Nutzer zeigen kann.</summary>
public sealed class VideoException(string message) : Exception(message);

public static unsafe class FF
{
    static readonly Lock Gate = new();
    static bool _ready;

    public static string LibraryPath { get; private set; } = "";

    public static string FfmpegExe =>
        Path.Combine(LibraryPath, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "../bin/ffmpeg");

    /// <summary>Lädt die FFmpeg-Bibliotheken: VIDF_FFMPEG, sonst der Ordner "ffmpeg" neben dem Programm.</summary>
    public static void Init()
    {
        lock (Gate)
        {
            if (_ready) return;
            var path = Environment.GetEnvironmentVariable("VIDF_FFMPEG");
            LibraryPath = string.IsNullOrEmpty(path) ? Path.Combine(AppContext.BaseDirectory, "ffmpeg") : path;
            ffmpeg.RootPath = LibraryPath;
            try { ffmpeg.av_log_set_level(ffmpeg.AV_LOG_FATAL); }
            catch (Exception e) when (e is NotSupportedException or DllNotFoundException)
            {
                throw new VideoException("Der Ordner „ffmpeg“ neben dem Programm fehlt oder ist unvollständig. Bitte vid-f neu installieren.");
            }
            _ready = true;
        }
    }

    public static string Error(int code)
    {
        var buf = stackalloc byte[256];
        ffmpeg.av_strerror(code, buf, 256);
        return Marshal.PtrToStringUTF8((nint)buf) ?? code.ToString();
    }

    public static int Check(int code, string what) =>
        code < 0 ? throw new VideoException($"{what}: {Error(code)}") : code;
}
