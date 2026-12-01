using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using ZoneCore.Ec;
using ZoneCore.Power;

namespace ZoneCore.Ipc;

/// <summary>One request per pipe connection, one JSON line each way.</summary>
public sealed record ServiceRequest(string Cmd, double? Watts = null, string? FanMode = null, int? FanDuty = null, int? Pid = null);

public sealed record ServiceResponse(bool Ok, string? Error = null, TdpReading? Tdp = null, double? DesiredTdp = null,
    bool Enforce = false, string? Version = null, FanReading? Fan = null, string? FanError = null,
    string? FanMode = null, int? FanFixedDuty = null);

/// <summary>
/// Client for ZoneService (\\.\pipe\ZoneControl). Commands:
///   status                → current SMU reading + desired TDP + fan (EC, read-only)
///   tdp.set  {Watts}      → apply now and keep it applied (after resume / if something else changes it)
///   tdp.clear             → stop managing TDP and put back the value from before the service first changed it
///   fan.get               → fan reading + mode
///   fan.set {FanMode: auto|fixed|curve, FanDuty?}  → fan control (auto = EC's own curve)
///   pad.hide {Pid}        → hide the physical gamepad from every process except Pid (HidHide); undone when Pid exits
///   pad.show              → make it visible again
///   panel.quit {Pid}      → the user closed the panel on purpose; the service will not restart it in that session
///                           until the next logon/unlock
/// </summary>
public static class ServiceClient
{
    public const string PipeName = "ZoneControl";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static ServiceResponse Call(ServiceRequest req, int timeoutMs = 3000)
    {
        using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.None);
        try { pipe.Connect(timeoutMs); }
        catch (TimeoutException) { throw new ZoneException("ZoneService is not running."); }
        var line = JsonSerializer.Serialize(req, Json) + "\n";
        var bytes = Encoding.UTF8.GetBytes(line);
        pipe.Write(bytes, 0, bytes.Length);
        pipe.Flush();
        using var reader = new StreamReader(pipe, Encoding.UTF8);
        // Never wait forever: a stuck service must not freeze the panel.
        var readTask = reader.ReadLineAsync();
        if (!readTask.Wait(15000)) { pipe.Dispose(); throw new ZoneException("ZoneService did not answer within 15 s."); }
        var resp = readTask.Result ?? throw new ZoneException("ZoneService closed the connection.");
        return JsonSerializer.Deserialize<ServiceResponse>(resp, Json) ?? throw new ZoneException("Bad response from ZoneService.");
    }

    /// <summary>True if the service pipe exists. Enumerates pipes instead of opening one (opening would count as a client).</summary>
    public static bool IsRunning()
    {
        try
        {
            return Directory.EnumerateFiles(@"\\.\pipe\")
                .Any(p => p.EndsWith(@"\" + PipeName, StringComparison.OrdinalIgnoreCase));
        }
        catch (IOException) { return false; }
    }

    public static ServiceResponse CallChecked(ServiceRequest req)
    {
        var r = Call(req);
        if (!r.Ok) throw new ZoneException("ZoneService: " + r.Error);
        return r;
    }

    public static string Serialize<T>(T v) => JsonSerializer.Serialize(v, Json);
    public static T? Deserialize<T>(string s) => JsonSerializer.Deserialize<T>(s, Json);
}
