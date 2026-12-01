namespace ZoneService;

/// <summary>Tiny file + console log in %ProgramData%\ZoneControl\service.log (rotated at 1 MB).</summary>
internal static class Log
{
    private static readonly object Gate = new();
    public static string Dir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ZoneControl");
    private static string FilePath => Path.Combine(Dir, "service.log");

    public static void Write(string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {msg}";
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 1_000_000) File.Move(FilePath, FilePath + ".1", overwrite: true);
                File.AppendAllText(FilePath, line + Environment.NewLine);
            }
            catch (Exception) { /* logging must never break the service */ }
            if (Environment.UserInteractive || Program.ConsoleMode) Console.WriteLine(line);
        }
    }
}
