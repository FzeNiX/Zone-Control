using System.IO;

namespace ZonePanel;

/// <summary>Small log in %LOCALAPPDATA%\ZoneControl\panel.log (rotated at 512 KB): start, quit, errors.</summary>
internal static class PanelLog
{
    private static readonly object Gate = new();
    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZoneControl");
    private static string FilePath => Path.Combine(Dir, "panel.log");

    public static void Write(string msg)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 512_000) File.Move(FilePath, FilePath + ".1", overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {msg}{Environment.NewLine}");
            }
            catch (Exception) { }
        }
    }
}
