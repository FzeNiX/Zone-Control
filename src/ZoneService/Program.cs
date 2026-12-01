using System.ServiceProcess;

namespace ZoneService;

/// <summary>
/// ZoneService: privileged half of ZoneControl (runs as LocalSystem).
///   zoneservice.exe              run as a Windows service (started by the SCM)
///   zoneservice.exe --console    run in the foreground (testing; needs an elevated prompt)
/// </summary>
internal static class Program
{
    public const string ServiceName = "ZoneControlService";
    public static bool ConsoleMode { get; private set; }

    private static int Main(string[] args)
    {
        if (args.Any(a => a.Equals("--console", StringComparison.OrdinalIgnoreCase)))
        {
            ConsoleMode = true;
            using var core = new ServiceCore();
            core.Start();
            Console.WriteLine("ZoneService running in console mode. Ctrl+C to stop.");
            var done = new ManualResetEventSlim();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; done.Set(); };
            done.Wait();
            core.Stop();
            return 0;
        }
        ServiceBase.Run(new WinService());
        return 0;
    }
}

internal sealed class ServiceCore : IDisposable
{
    private readonly TdpKeeper _tdp = new();
    private readonly FanReader _fan = new();
    private readonly HideKeeper _hide = new();
    private readonly PanelLauncher _launcher = new();
    private PipeServer? _pipe;

    public void Start()
    {
        Log.Write($"ZoneService {typeof(ServiceCore).Assembly.GetName().Version} starting (pid {Environment.ProcessId})");
        _tdp.Start();
        _fan.Start();
        _hide.Start();
        _launcher.Start();
        _pipe = new PipeServer(_tdp, _fan, _hide, _launcher);
        _pipe.Start();
    }

    public void OnResume() { _fan.OnResume(); _tdp.OnResume(); }
    public void OnSuspend() => _fan.OnSuspend();
    public void OnSessionChange(uint sessionId, string why) => _launcher.OnSessionChange(sessionId, why);

    public void Stop()
    {
        _pipe?.Stop();
        Log.Write("ZoneService stopped");
    }

    public void Dispose() { _launcher.Dispose(); _hide.Dispose(); _fan.Dispose(); _tdp.Dispose(); }
}

internal sealed class WinService : ServiceBase
{
    private readonly ServiceCore _core = new();

    public WinService()
    {
        ServiceName = Program.ServiceName;
        CanHandlePowerEvent = true;
        CanHandleSessionChangeEvent = true;
        CanShutdown = true;
    }

    protected override void OnStart(string[] args) => _core.Start();
    protected override void OnStop() { _core.Stop(); _core.Dispose(); }
    protected override void OnShutdown() => OnStop();

    protected override void OnSessionChange(SessionChangeDescription d)
    {
        if (d.Reason is SessionChangeReason.SessionLogon or SessionChangeReason.SessionUnlock or SessionChangeReason.ConsoleConnect)
            _core.OnSessionChange((uint)d.SessionId, d.Reason.ToString());
    }

    protected override bool OnPowerEvent(PowerBroadcastStatus status)
    {
        if (status is PowerBroadcastStatus.ResumeAutomatic or PowerBroadcastStatus.ResumeSuspend) _core.OnResume();
        else if (status == PowerBroadcastStatus.Suspend) _core.OnSuspend();
        return true;
    }
}
