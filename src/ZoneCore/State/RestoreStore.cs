using System.Text.Json;
using System.Text.Json.Nodes;

namespace ZoneCore.State;

/// <summary>
/// Remembers the ORIGINAL value of each setting before ZoneCore first changes it, so it can be put back.
/// An entry is only written if none exists yet: repeated sets keep the value from before the first change.
/// Stored as JSON (default: state\restore.json next to the executable, else %LOCALAPPDATA%\ZoneControl).
/// </summary>
public sealed class RestoreStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public string Path { get; }

    public RestoreStore(string? path = null) => Path = path ?? DefaultPath();

    public static string DefaultPath()
    {
        var local = System.IO.Path.Combine(AppContext.BaseDirectory, "state");
        try
        {
            Directory.CreateDirectory(local);
            var probe = System.IO.Path.Combine(local, ".probe");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return System.IO.Path.Combine(local, "restore.json");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZoneControl");
            Directory.CreateDirectory(dir);
            return System.IO.Path.Combine(dir, "restore.json");
        }
    }

    private JsonObject Load() =>
        File.Exists(Path) ? JsonNode.Parse(File.ReadAllText(Path)) as JsonObject ?? new() : new();

    private void Save(JsonObject o)
    {
        if (o.Count == 0) { if (File.Exists(Path)) File.Delete(Path); return; }
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, o.ToJsonString(Json));
        File.Move(tmp, Path, overwrite: true);
    }

    /// <summary>Captures the current value via <paramref name="read"/> unless an original is already stored.</summary>
    public bool CaptureIfAbsent<T>(string key, Func<T> read)
    {
        var o = Load();
        if (o.ContainsKey(key)) return false;
        o[key] = JsonSerializer.SerializeToNode(read(), Json);
        Save(o);
        return true;
    }

    public bool TryGet<T>(string key, out T value)
    {
        var o = Load();
        if (o[key] is JsonNode n && n.Deserialize<T>(Json) is T v) { value = v; return true; }
        value = default!;
        return false;
    }

    public void Remove(string key)
    {
        var o = Load();
        if (o.Remove(key)) Save(o);
    }

    public IReadOnlyList<string> Keys => Load().Select(kv => kv.Key).ToList();

    public string Dump() => File.Exists(Path) ? File.ReadAllText(Path) : "{}";
}
