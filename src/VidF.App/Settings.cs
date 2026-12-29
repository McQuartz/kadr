using System.Text.Json;

namespace VidF.App;

public sealed class Settings
{
    public string Folder { get; set; } = "";
    public string Pattern { get; set; } = VidF.Core.NamePattern.Default;
    public int Format { get; set; }
    public bool Light { get; set; }

    static string File => Path.Combine(CrashLog.Folder, "einstellungen.json");

    public static Settings Load()
    {
        try
        {
            var s = System.IO.File.Exists(File) ? JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(File)) : null;
            if (s != null)
            {
                // Der alte Standardordner aus der Zeit als vid-f. Er bleibt liegen, neue Exporte gehen nach Bilder\Kadr.
                if (s.Folder == Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "vid-f")) s.Folder = "";
                s.Format = Math.Clamp(s.Format, 0, 3); return s;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    public void Save()
    {
        try { Directory.CreateDirectory(CrashLog.Folder); System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
