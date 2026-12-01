using System.Diagnostics;
using System.Windows;

namespace ZonePanel;

/// <summary>
/// Single instance. Command line:
///   zonepanel             start (or show the running instance)
///   zonepanel --hidden    start without showing (for autostart)
///   zonepanel --toggle    toggle the running instance
///   zonepanel --exit      close the running instance
/// </summary>
public partial class App : Application
{
    private const string Prefix = @"Local\ZoneControl.ZonePanel";
    public static bool Quitting { get; private set; }

    /// <summary>The only way to really exit (closing the window just hides it).</summary>
    public static void Quit()
    {
        Quitting = true;
        PanelLog.Write("quit");
        Current.Shutdown();
    }

    /// <summary>"Exit panel": also tell ZoneService not to start the panel again until the next logon/unlock.</summary>
    public static void QuitByUser()
    {
        try { ZoneCore.Ipc.ServiceClient.Call(new ZoneCore.Ipc.ServiceRequest("panel.quit", Pid: Environment.ProcessId), 2000); }
        catch (Exception) { /* service not running: nothing would restart us anyway */ }
        Quit();
    }

    private Mutex? _mutex;
    private bool _ownsMutex;
    private EventWaitHandle? _showEvt, _toggleEvt, _exitEvt;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        PanelLog.Write($"start pid {Environment.ProcessId} session {System.Diagnostics.Process.GetCurrentProcess().SessionId} args '{string.Join(' ', e.Args)}'");
        DispatcherUnhandledException += (_, ex) => { PanelLog.Write("UI exception: " + ex.Exception); };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => PanelLog.Write("fatal: " + ex.ExceptionObject);
        var args = e.Args.Select(a => a.ToLowerInvariant()).ToList();
        var config = PanelConfig.Load();
        Theme.Apply(args.IndexOf("--theme") is int ti && ti >= 0 && ti + 1 < args.Count ? args[ti + 1] : config.Theme);
        Loc.Init(args.IndexOf("--lang") is int li && li >= 0 && li + 1 < args.Count ? args[li + 1] : config.Language);

        int gi = args.IndexOf("--gyro-test");
        if (gi >= 0)
        {
            int secs = gi + 1 < args.Count && int.TryParse(args[gi + 1], out var n) ? n : 10;
            if (args.Contains("--always")) config.Gyro.Activation = "always";
            int rc = ZonePanel.MainWindow.GyroTest(config, secs);
            Console.Out.Flush();
            Shutdown(rc);
            return;
        }

        if (args.Contains("--svg-bounds"))
        {
            foreach (var l in SvgArt.Bounds()) Console.WriteLine(l);
            Console.Out.Flush();
            Shutdown();
            return;
        }

        int hk = args.IndexOf("--hotkey-test");
        if (hk >= 0)
        {
            var w = new MainWindow(config);
            _ = w.HotkeyTest(args.Skip(hk + 1).TakeWhile(x => !x.StartsWith("--")))
                .ContinueWith(t => { if (t.Exception != null) Console.WriteLine("error: " + t.Exception.InnerException?.Message); Console.Out.Flush(); Dispatcher.Invoke(Quit); });
            return;
        }

        if (args.Contains("--profile-test"))
        {
            var w = new MainWindow(config);
            var p = new ZonePanel.Services.GameProfile
            {
                Tdp = 12, FanMode = "Fixed", FanDuty = 40,
                Buttons = new() { ["M1"] = Convert.ToHexString(ZoneCore.Hid.ButtonMapping.Parse(new[] { "key:f" }).Raw) },
            };
            System.Diagnostics.Process? np = null;
            _ = w.ProfileSelfTest("notepad.exe", p,
                async () => { np = System.Diagnostics.Process.Start("notepad.exe"); await Task.Delay(1500); Console.WriteLine("notepad started"); },
                async () => { foreach (var x in System.Diagnostics.Process.GetProcessesByName("notepad")) x.Kill(); await Task.Delay(500); Console.WriteLine("notepad killed"); },
                Console.WriteLine)
              .ContinueWith(t => { if (t.Exception != null) Console.WriteLine("error: " + t.Exception.InnerException?.Message); Console.Out.Flush(); Dispatcher.Invoke(Quit); });
            return;
        }

        int si = args.IndexOf("--snapshot");
        if (si >= 0 && si + 1 < e.Args.Length && args.Contains("--mapper"))
        {
            var mw = new MainWindow(config);
            _ = mw.MapperSnapshotAsync(e.Args[si + 1]).ContinueWith(t => { if (t.Exception != null) Console.WriteLine(t.Exception); Dispatcher.Invoke(Quit); });
            return;
        }
        if (si >= 0 && si + 1 < e.Args.Length)
        {
            var w = new MainWindow(config);
            _ = w.SnapshotAsync(e.Args[si + 1], args.Contains("--perf") ? "perf" : args.Contains("--pad") ? "pad" : args.Contains("--map") ? "map" : null,
                args.IndexOf("--height") is int hi && hi >= 0 && hi + 1 < args.Count && int.TryParse(args[hi + 1], out int hp) ? hp : null,
                args.Contains("--flip-theme")).ContinueWith(_ => Dispatcher.Invoke(Quit));
            return;
        }

        // Hand-over from a non-elevated instance that restarted us as admin.
        int wi = args.IndexOf("--wait-pid");
        if (wi >= 0 && wi + 1 < args.Count && int.TryParse(args[wi + 1], out int pid))
        {
            try { Process.GetProcessById(pid).WaitForExit(5000); } catch (ArgumentException) { }
        }

        _mutex = new Mutex(true, Prefix + ".Instance", out bool first);
        if (!first && args.Contains("--hidden"))
        {
            // Autostart/watchdog start while a panel already runs: nothing to do (do not pop it up).
            PanelLog.Write("already running; --hidden start ignored");
            Shutdown();
            return;
        }
        if (!first)
        {
            string which = args.Contains("--exit") ? ".Exit" : args.Contains("--toggle") ? ".Toggle" : ".Show";
            try
            {
                using var evt = EventWaitHandle.OpenExisting(Prefix + which);
                evt.Set();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
            {
                // The running instance is elevated; a normal process cannot signal it.
                MessageBox.Show(Loc.L("ZonePanel đang chạy với quyền admin. Hãy dùng nút ZOTAC hoặc chạy lệnh này với quyền admin."),
                    "ZonePanel", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            Shutdown();
            return;
        }
        _ownsMutex = true;
        if (args.Contains("--exit")) { Shutdown(); return; } // nothing running

        _showEvt = new EventWaitHandle(false, EventResetMode.AutoReset, Prefix + ".Show");
        _toggleEvt = new EventWaitHandle(false, EventResetMode.AutoReset, Prefix + ".Toggle");
        _exitEvt = new EventWaitHandle(false, EventResetMode.AutoReset, Prefix + ".Exit");

        var win = new MainWindow(config);
        MainWindow = win;
        win.InitHidden();

        Listen(_showEvt, () => win.ShowPanel());
        Listen(_toggleEvt, () => win.TogglePanel());
        Listen(_exitEvt, Quit);

        if (!args.Contains("--hidden")) win.ShowPanel();
    }

    private void Listen(EventWaitHandle h, Action a)
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                h.WaitOne();
                Dispatcher.BeginInvoke(a);
            }
        }) { IsBackground = true };
        t.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        (MainWindow as MainWindow)?.Cleanup();
        if (_ownsMutex) _mutex?.ReleaseMutex();
        base.OnExit(e);
    }
}
