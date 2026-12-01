using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using ZoneCore;
using ZoneCore.Ipc;

namespace ZoneService;

/// <summary>
/// \\.\pipe\ZoneControl. Local authenticated users may connect (that is the point: the panel runs unelevated);
/// network logons are denied. Every value is range-checked by ZoneCore before it reaches hardware.
/// </summary>
internal sealed class PipeServer
{
    private const int MaxInstances = 4;
    private readonly TdpKeeper _tdp;
    private readonly FanReader _fan;
    private readonly HideKeeper _hide;
    private readonly PanelLauncher _launcher;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _loops = new();
    private string? _lastError;

    public PipeServer(TdpKeeper tdp, FanReader fan, HideKeeper hide, PanelLauncher launcher) { _tdp = tdp; _fan = fan; _hide = hide; _launcher = launcher; }

    public void Start()
    {
        for (int i = 0; i < MaxInstances; i++) _loops.Add(Task.Run(() => Loop(_cts.Token)));
        Log.Write($@"pipe \\.\pipe\{ServiceClient.PipeName} listening");
    }

    public void Stop()
    {
        _cts.Cancel();
        try { Task.WaitAll(_loops.ToArray(), 2000); } catch (AggregateException) { }
    }

    private static PipeSecurity Security()
    {
        var ps = new PipeSecurity();
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        return ps;
    }

    private async Task Loop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = NamedPipeServerStreamAcl.Create(ServiceClient.PipeName, PipeDirection.InOut, MaxInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, Security());
                await pipe.WaitForConnectionAsync(ct);
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(5000);
                var line = await reader.ReadLineAsync(timeout.Token);
                var resp = Handle(line);
                var bytes = Encoding.UTF8.GetBytes(ServiceClient.Serialize(resp) + "\n");
                await pipe.WriteAsync(bytes, ct);
                await pipe.FlushAsync(ct);
                pipe.WaitForPipeDrain();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                if (e.Message != _lastError) Log.Write("pipe error: " + e.Message);
                _lastError = e.Message;
                await Task.Delay(1000, CancellationToken.None);
            }
        }
    }

    private ServiceResponse Handle(string? line)
    {
        ServiceRequest? req;
        try { req = line is null ? null : ServiceClient.Deserialize<ServiceRequest>(line); }
        catch (Exception) { req = null; }
        if (req is null) return new ServiceResponse(false, "bad request");

        string version = typeof(PipeServer).Assembly.GetName().Version?.ToString() ?? "?";
        try
        {
            switch (req.Cmd)
            {
                case "status":
                {
                    var (fan, fanErr) = _fan.Read();
                    return new ServiceResponse(true, Tdp: _tdp.Read(), DesiredTdp: _tdp.Desired, Enforce: _tdp.Enforce, Version: version,
                        Fan: fan, FanError: fanErr, FanMode: _fan.Settings.Mode.ToString(), FanFixedDuty: _fan.Settings.FixedDuty);
                }
                case "fan.get":
                {
                    var (fan, fanErr) = _fan.Read();
                    return new ServiceResponse(fan != null, fanErr, Fan: fan, FanError: fanErr, Version: version,
                        FanMode: _fan.Settings.Mode.ToString(), FanFixedDuty: _fan.Settings.FixedDuty);
                }
                case "fan.set":
                {
                    if (!Enum.TryParse<FanMode>(req.FanMode, true, out var mode)) return new ServiceResponse(false, "FanMode must be auto, fixed or curve");
                    _fan.Set(mode, req.FanDuty);
                    var (fan, fanErr) = _fan.Read();
                    return new ServiceResponse(true, Fan: fan, FanError: fanErr, Version: version,
                        FanMode: _fan.Settings.Mode.ToString(), FanFixedDuty: _fan.Settings.FixedDuty);
                }
                case "tdp.set" when req.Watts is double w:
                    _tdp.Set(w);
                    return new ServiceResponse(true, Tdp: _tdp.Read(), DesiredTdp: _tdp.Desired, Enforce: _tdp.Enforce, Version: version);
                case "pad.hide" when req.Pid is int pid:
                {
                    var devs = _hide.Hide(pid);
                    return new ServiceResponse(true, Error: string.Join(" | ", devs), Version: version);
                }
                case "panel.quit" when req.Pid is int qpid:
                    _launcher.UserQuit(qpid);
                    return new ServiceResponse(true, Version: version);
                case "pad.show":
                    _hide.Release("client request");
                    return new ServiceResponse(true, Version: version);
                case "tdp.clear":
                    var lines = _tdp.Clear();
                    return new ServiceResponse(true, Error: string.Join(" | ", lines), Tdp: _tdp.Read(), DesiredTdp: null, Version: version);
                default:
                    return new ServiceResponse(false, $"unknown command '{req.Cmd}'");
            }
        }
        catch (ZoneException e) { return new ServiceResponse(false, e.Message); }
        catch (Exception e)
        {
            Log.Write($"{req.Cmd} failed: {e}");
            return new ServiceResponse(false, e.Message);
        }
    }
}
