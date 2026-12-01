using System.Globalization;
using ZoneCore;
using ZoneCore.Device;
using ZoneCore.Ec;
using ZoneCore.Ipc;
using ZoneCore.Power;

namespace ZoneCtl;

internal static class Program
{
    private const string Usage = """
        zonectl - ZOTAC ZONE control (phase 0)

          status                              all readings
          tdp get                             STAPM/fast/slow limits + live values (admin)
          tdp set <W>                         set stapm=fast=slow (8-28 W; 28-30 needs --force)
          tdp set --stapm W --fast W --slow W  (separate limits: direct only)
                                              with ZoneService running, 'tdp set <W>' goes through it
                                              (kept applied after sleep); --direct bypasses it
          svc status | svc clear              ZoneService state / stop managing TDP and restore
          fan                                 fan rpm/duty/mode + CPU temp from the EC (PawnIO)
          fan set <0-100> | fan curve | fan auto   fixed duty / temperature curve (fan.json) / EC control
                                              (via ZoneService; --direct writes once; ZOTAC service must be stopped)
          epp get | epp set <0-100> [--ac N] [--dc N]
          powermode get | powermode set efficiency|balanced|performance
          brightness [get] | brightness set <0-100>
          volume [get] | volume set <0-100> | volume mute | volume unmute
          saved                               originals stored before first change
          restore [all|<key> ...]             keys: tdp epp powermode brightness volume
                                              hid-deadzone hid-trigger hid-vibration hid-led hid-colors0 hid-colors1 hid-map-<button>

        controller firmware (HID; changes last until power-off unless 'hid save'):
          hid list | hid info
          hid deadzone [set <Lin> <Lout> <Rin> <Rout>]     % (inner = centre, outer = edge)
          hid trigger  [set <Lstart> <Lend> <Rstart> <Rend>]
          hid vibration [set <left> <right>]  0-100
          hid led [set [--brightness 0|25|50|75|100] [--effect rainbow|breathe|stars|fade|dance|flash|wink|random|off]
                       [--speed slow|normal|fast]]
          hid colors <0|1> [set RRGGBB (one for all) | 10 x RRGGBB]
          hid curve <0|1>                     stick response curve (4 x,y points)
          hid map [<button> [<targets>|none]] remap a button of the active profile, e.g. 'hid map M1 key:f',
                                              'hid map M2 ctrl+shift+key:s', 'hid map RB a' (targets: a b x y lb rb lt rt
                                              up down left right ls rs | ctrl shift alt win | key:<name> | lmb rmb mmb wheelup)
          hid save                            write current settings to controller flash
        """;

    private static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            return Run(args);
        }
        catch (ZoneException e)
        {
            Console.Error.WriteLine("error: " + e.Message);
            return 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("error: " + e.Message);
            return 1;
        }
        catch (UsageException e)
        {
            Console.Error.WriteLine("usage: " + e.Message);
            return 2;
        }
    }

    private sealed class UsageException(string m) : Exception(m);

    private static int Run(string[] a)
    {
        string cmd = a.Length > 0 ? a[0].ToLowerInvariant() : "help";
        string sub = a.Length > 1 ? a[1].ToLowerInvariant() : "get";
        var settings = new ZoneSettings();
        switch (cmd)
        {
            case "status":
                Status();
                return 0;

            case "tdp" when sub == "get":
                PrintTdp(ReadTdp(direct: a.Contains("--direct")));
                return 0;
            case "tdp" when sub == "set":
            {
                var limits = ParseTdp(a);
                bool force = a.Contains("--force");
                foreach (var w in new[] { limits.Stapm, limits.Fast, limits.Slow })
                    if (w > 28 && !force) throw new UsageException($"{w} W > 28 W; add --force (hard max {TdpController.MaxWatts} W).");
                if (UseService(a))
                {
                    if (limits.Stapm != limits.Fast || limits.Fast != limits.Slow)
                        throw new UsageException("ZoneService manages one value for stapm/fast/slow; use --direct for separate limits.");
                    var r = ServiceClient.CallChecked(new ServiceRequest("tdp.set", limits.Stapm));
                    Console.WriteLine($"TDP set via ZoneService (kept applied). Now: {r.Tdp?.Limits}  (undo: zonectl svc clear)");
                    return 0;
                }
                settings.SetTdp(limits);
                using var t = new TdpController();
                Console.WriteLine($"TDP set. Now: {t.ReadLimits()}  (restore: zonectl restore tdp)");
                return 0;
            }

            case "epp" when sub == "get":
            {
                var e = Epp.Read();
                Console.WriteLine($"EPP {e.Epp}  EPP1 {e.Epp1}  scheme {e.Scheme}");
                return 0;
            }
            case "epp" when sub == "set":
            {
                var cur = Epp.Read().Epp;
                uint? v = a.Length > 2 && !a[2].StartsWith("--") ? ParseU(a[2]) : null;
                uint ac = Opt(a, "--ac") ?? v ?? cur.Ac;
                uint dc = Opt(a, "--dc") ?? v ?? cur.Dc;
                if (v is null && Opt(a, "--ac") is null && Opt(a, "--dc") is null) throw new UsageException("epp set <0-100> [--ac N] [--dc N]");
                settings.SetEpp(new AcDc(ac, dc));
                Console.WriteLine($"EPP set. Now: {Epp.Read().Epp}  (restore: zonectl restore epp)");
                return 0;
            }

            case "powermode" when sub == "get":
                PrintPowerMode();
                return 0;
            case "powermode" when sub == "set":
            {
                if (a.Length < 3) throw new UsageException("powermode set efficiency|balanced|performance");
                var mode = a[2].ToLowerInvariant() switch
                {
                    "efficiency" or "battery" or "eff" => PowerModeKind.Efficiency,
                    "balanced" or "bal" => PowerModeKind.Balanced,
                    "performance" or "perf" or "best" => PowerModeKind.Performance,
                    _ => throw new UsageException("powermode set efficiency|balanced|performance"),
                };
                settings.SetPowerMode(mode);
                PrintPowerMode();
                return 0;
            }

            case "brightness" when sub == "get":
                Console.WriteLine($"Brightness {Brightness.Get()}%");
                return 0;
            case "brightness" when sub == "set":
                if (a.Length < 3) throw new UsageException("brightness set <0-100>");
                settings.SetBrightness((int)ParseU(a[2]));
                Console.WriteLine($"Brightness {Brightness.Get()}%");
                return 0;

            case "volume" when sub == "get":
                PrintVolume();
                return 0;
            case "volume" when sub is "set" or "mute" or "unmute":
                if (sub == "set" && a.Length < 3) throw new UsageException("volume set <0-100>");
                settings.SetVolume(sub == "set" ? (int)ParseU(a[2]) : null, sub == "set" ? null : sub == "mute");
                PrintVolume();
                return 0;

            case "saved":
                Console.WriteLine($"# {settings.Store.Path}");
                Console.WriteLine(settings.Store.Dump());
                return 0;

            case "restore":
            {
                var keys = a.Length < 2 || sub == "all" ? null : a.Skip(1).Select(k => k.ToLowerInvariant()).ToArray();
                if (keys?.FirstOrDefault(k => !ZoneSettings.AllKeys.Contains(k) && !k.StartsWith("hid-map-")) is string bad) throw new UsageException($"unknown key '{bad}'");
                var lines = settings.Restore(keys);
                if (lines.Count == 0) Console.WriteLine("Nothing to restore.");
                foreach (var l in lines) Console.WriteLine(l);
                return lines.Any(l => l.Contains("FAILED")) ? 1 : 0;
            }

            case "hid":
                return RunHid(a, settings);

            case "fan" when (sub is "set" or "auto" or "curve") && UseService(a):
            {
                var mode = sub == "set" ? "fixed" : sub;
                int? duty = sub == "set" ? (a.Length > 2 ? (int)ParseU(a[2]) : throw new UsageException("fan set <0-100>")) : null;
                var r = ServiceClient.CallChecked(new ServiceRequest("fan.set", FanMode: mode, FanDuty: duty));
                Console.WriteLine($"Fan mode {r.FanMode}" + (r.FanMode == "Fixed" ? $" {r.FanFixedDuty}%" : "") + " (kept by ZoneService)");
                System.Threading.Thread.Sleep(2500);
                PrintFan(ServiceClient.CallChecked(new ServiceRequest("fan.get")).Fan!);
                return 0;
            }
            case "fan" when sub is "set" or "auto":
            {
                // Direct EC write (admin, no ZoneService): testing only, nothing keeps it applied.
                using var ec = ZoneEc.Open();
                if (sub == "auto") { ec.SetAuto(); Console.WriteLine("Fan back to EC automatic control."); }
                else
                {
                    if (a.Length < 3) throw new UsageException("fan set <0-100>");
                    int applied = ec.SetManualDuty((int)ParseU(a[2]));
                    Console.WriteLine($"Fan manual {applied}%  (undo: zonectl fan auto)");
                }
                System.Threading.Thread.Sleep(1500);
                PrintFan(ec.ReadFan());
                return 0;
            }
            case "fan":
            {
                FanReading f;
                if (UseService(a)) f = ServiceClient.CallChecked(new ServiceRequest("fan.get")).Fan!;
                else { using var ec = ZoneCore.Ec.ZoneEc.Open(); f = ec.ReadFan(); }
                PrintFan(f);
                return 0;
            }

            case "ec" when sub == "dump":
            {
                // Read-only EC RAM hex dump (research aid): zonectl ec dump <startHex> <count>
                ushort start = a.Length > 2 ? Convert.ToUInt16(a[2], 16) : (ushort)0x400;
                int count = a.Length > 3 ? (int)ParseU(a[3]) : 256;
                using var ec = ZoneEc.Open();
                for (int row = 0; row < count; row += 16)
                {
                    var sb = new System.Text.StringBuilder($"{start + row:X4}:");
                    for (int i = 0; i < 16 && row + i < count; i++) sb.Append($" {ec.Read((ushort)(start + row + i)):X2}");
                    Console.WriteLine(sb);
                }
                return 0;
            }

            case "xinput":
            {
                // Diagnostic: XInput slots visible to THIS process (zonectl is not on the HidHide allow-list).
                for (uint i = 0; i < 4; i++)
                {
                    uint rc = XInputGetState(i, out var st);
                    Console.WriteLine(rc == 0 ? $"slot {i}: connected (buttons 0x{st.Buttons:X4} LT {st.LT} RT {st.RT})" : $"slot {i}: -");
                }
                return 0;
            }

            case "svc" when sub is "get" or "status":
            {
                if (!ServiceClient.IsRunning()) { Console.WriteLine("ZoneService: not running"); return 1; }
                var r = ServiceClient.CallChecked(new ServiceRequest("status"));
                Console.WriteLine($"ZoneService {r.Version}: desired TDP {(r.DesiredTdp is double d ? $"{d:0.#} W" : "none (not managing)")}, enforce={r.Enforce}");
                if (r.Tdp != null) PrintTdp(r.Tdp);
                return 0;
            }
            case "svc" when sub == "clear":
            {
                var r = ServiceClient.CallChecked(new ServiceRequest("tdp.clear"));
                Console.WriteLine($"ZoneService no longer manages TDP. {r.Error}");
                if (r.Tdp != null) PrintTdp(r.Tdp);
                return 0;
            }

            case "help" or "-h" or "--help" or "/?":
                Console.WriteLine(Usage);
                return 0;
            default:
                Console.Error.WriteLine(Usage);
                return 2;
        }
    }

    private static int RunHid(string[] a, ZoneSettings settings)
    {
        string what = a.Length > 1 ? a[1].ToLowerInvariant() : "info";
        if (what == "dials")
        {
            // Listen to the dials' HID reports for N seconds (mi_01&col01, report 3).
            int secs = a.Length > 2 ? (int)ParseU(a[2]) : 10;
            var info = new[] { "vid_1ee9&pid_1590", "vid_1e19&pid_1590" }
                .SelectMany(v => ZoneCore.Hid.HidDevice.Enumerate(v, "mi_01&col01"))
                .FirstOrDefault(i => i.UsagePage == 1 && i.Usage == 5) ?? throw new ZoneException("dial interface not found");
            using var dev = ZoneCore.Hid.HidDevice.Open(info);
            Console.WriteLine($"listening {secs}s on {info.Path}");
            var end = DateTime.UtcNow.AddSeconds(secs);
            int n = 0;
            while (DateTime.UtcNow < end)
            {
                var r = dev.Read(500);
                if (r == null) continue;
                n++;
                string what2 = r.Length >= 4 && r[0] == 3
                    ? string.Join(" ", new[] { ((r[3] & 1) != 0, "R+"), ((r[3] & 2) != 0, "R-"), ((r[3] & 8) != 0, "L+"), ((r[3] & 16) != 0, "L-") }.Where(t => t.Item1).Select(t => t.Item2))
                    : "";
                Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {Convert.ToHexString(r)} {what2}");
            }
            Console.WriteLine($"{n} report(s)");
            return 0;
        }
        if (what == "list")
        {
            foreach (var i in ZoneCore.Hid.ZoneGamepad.ListInterfaces())
                Console.WriteLine($"{i.Vid:X4}:{i.Pid:X4} usage {i.UsagePage:X}/{i.Usage:X} in={i.InputLength} out={i.OutputLength} feat={i.FeatureLength}  {i.Path}");
            return 0;
        }
        using var g = ZoneCore.Hid.ZoneGamepad.Open();
        bool set = a.Length > 2 && a[2].Equals("set", StringComparison.OrdinalIgnoreCase);
        byte[] Bytes(int from, int n)
        {
            if (a.Length < from + n) throw new UsageException($"need {n} values");
            return a.Skip(from).Take(n).Select(x => (byte)ParseU(x)).ToArray();
        }
        switch (what)
        {
            case "info":
            {
                var i = g.GetInfo();
                Console.WriteLine($"Controller  {i.Vid:X4}:{i.Pid:X4} id {i.DeviceId:X16} fw {i.Firmware} hw {i.Hardware} LED zones {i.LedZones}");
                Console.WriteLine($"Profile     {g.GetProfile()} of {g.GetProfileCount()}");
                Console.WriteLine($"Stick DZ    {g.GetStickDeadzone()}");
                Console.WriteLine($"Trigger DZ  {g.GetTriggerDeadzone()}");
                Console.WriteLine($"Vibration   {g.GetVibration()}");
                Console.WriteLine($"Cursor spd  {g.GetCursorSpeed()}");
                Console.WriteLine($"LED         {ZoneSettings.ReadLed(g)}");
                for (int k = 0; k < 2; k++) Console.WriteLine($"Colours {k}   {string.Join(" ", g.GetLedColors(k).Select(c => c.ToString()))}");
                for (int k = 0; k < 2; k++) Console.WriteLine($"Curve {(k == 0 ? "L" : "R")}     {string.Join(",", g.GetStickCurve(k).Points)}");
                return 0;
            }
            case "deadzone":
                if (set) { var b = Bytes(3, 4); settings.SetStickDeadzone(g, new(b[0], b[1], b[2], b[3])); }
                Console.WriteLine($"Stick DZ    {g.GetStickDeadzone()}");
                return 0;
            case "trigger":
                if (set) { var b = Bytes(3, 4); settings.SetTriggerDeadzone(g, new(b[0], b[1], b[2], b[3])); }
                Console.WriteLine($"Trigger DZ  {g.GetTriggerDeadzone()}");
                return 0;
            case "vibration":
                if (set) { var b = Bytes(3, 2); settings.SetVibration(g, new(b[0], b[1])); }
                Console.WriteLine($"Vibration   {g.GetVibration()}");
                return 0;
            case "led":
                if (set)
                {
                    byte? br = Opt(a, "--brightness") is uint x ? (byte)x : null;
                    ZoneCore.Hid.LightEffect? ef = OptS(a, "--effect") is string e
                        ? Enum.TryParse<ZoneCore.Hid.LightEffect>(e, true, out var ev) ? ev : throw new UsageException($"unknown effect '{e}'") : null;
                    ZoneCore.Hid.LightSpeed? sp = OptS(a, "--speed") is string sv
                        ? Enum.TryParse<ZoneCore.Hid.LightSpeed>(sv, true, out var spv) ? spv : throw new UsageException($"unknown speed '{sv}'") : null;
                    if (br is null && ef is null && sp is null) throw new UsageException("hid led set --brightness/--effect/--speed");
                    settings.SetLed(g, br, ef, sp);
                }
                Console.WriteLine($"LED         {ZoneSettings.ReadLed(g)}");
                return 0;
            case "colors" or "colours":
            {
                if (a.Length < 3) throw new UsageException("hid colors <0|1> [set ...]");
                int k = (int)ParseU(a[2]);
                if (a.Length > 3 && a[3].Equals("set", StringComparison.OrdinalIgnoreCase))
                {
                    var cols = a.Skip(4).Select(ZoneCore.Hid.Rgb.Parse).ToList();
                    if (cols.Count == 1) cols = Enumerable.Repeat(cols[0], 10).ToList();
                    settings.SetLedColors(g, k, cols);
                }
                Console.WriteLine($"Colours {k}   {string.Join(" ", g.GetLedColors(k).Select(c => c.ToString()))}");
                return 0;
            }
            case "curve":
            {
                int k = a.Length > 2 ? (int)ParseU(a[2]) : 0;
                Console.WriteLine($"Curve {k}     {string.Join(",", g.GetStickCurve(k).Points)}");
                return 0;
            }
            case "map":
            {
                // hid map                      list all buttons
                // hid map <button>             show one
                // hid map <button> <targets>   remap, e.g. hid map M1 key:f  |  hid map M2 ctrl+shift+key:s  |  hid map M1 none
                if (a.Length == 2)
                {
                    foreach (var b in Enum.GetValues<ZoneCore.Hid.PadButton>()) Console.WriteLine($"{b,-12} -> {g.GetButtonMap(b)}");
                    return 0;
                }
                if (!Enum.TryParse<ZoneCore.Hid.PadButton>(a[2], true, out var src)) throw new UsageException($"unknown button '{a[2]}' ({string.Join(" ", Enum.GetNames<ZoneCore.Hid.PadButton>())})");
                if (a.Length > 3)
                {
                    var map = ZoneCore.Hid.ButtonMapping.Parse(a.Skip(3));
                    settings.SetButtonMap(g, src, map);
                }
                Console.WriteLine($"{src,-12} -> {g.GetButtonMap(src)}");
                return 0;
            }
            case "save":
                g.SaveConfig();
                Console.WriteLine("Saved to controller flash.");
                return 0;
            default:
                throw new UsageException("hid list|info|deadzone|trigger|vibration|led|colors|curve|save");
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct XState { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }

    [System.Runtime.InteropServices.DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState(uint index, out XState state);

    /// <summary>ZoneService is used for TDP when it is running, unless --direct is given.</summary>
    private static bool UseService(string[] a) => !a.Contains("--direct") && ServiceClient.IsRunning();

    private static TdpReading ReadTdp(bool direct = false)
    {
        if (!direct && ServiceClient.IsRunning())
        {
            try { if (ServiceClient.CallChecked(new ServiceRequest("status")).Tdp is { } r) return r; }
            catch (ZoneException) { /* fall back to direct access */ }
        }
        using var t = new TdpController();
        return t.Read();
    }

    private static void Status()
    {
        Section("TDP", () => PrintTdp(ReadTdp()));
        Section("Fan", () =>
        {
            if (UseService(Array.Empty<string>())) PrintFan(ServiceClient.CallChecked(new ServiceRequest("fan.get")).Fan!);
            else { using var ec = ZoneCore.Ec.ZoneEc.Open(); PrintFan(ec.ReadFan()); }
        });
        Section("EPP", () => { var e = Epp.Read(); Console.WriteLine($"EPP        {e.Epp}  (EPP1 {e.Epp1}, scheme {e.Scheme})"); });
        Section("Power mode", PrintPowerMode);
        Section("Battery", () =>
        {
            var b = Battery.Read();
            if (!b.Present) { Console.WriteLine("Battery    none"); return; }
            var state = b.AcOnline == true ? (b.Charging == true ? "AC, charging" : "AC") : "on battery";
            var rate = b.DischargeRateMw > 0 ? $", -{b.DischargeRateMw / 1000.0:0.0} W" : b.ChargeRateMw > 0 ? $", +{b.ChargeRateMw / 1000.0:0.0} W" : "";
            var time = b.RemainingSeconds is int s ? $", {s / 3600}h{s / 60 % 60:00}m left" : "";
            var cap = b.FullChargeMwh is int f ? $", full {f / 1000.0:0.0} Wh" + (b.DesignMwh is int d && d > 0 ? $" / design {d / 1000.0:0.0} Wh" : "") : "";
            Console.WriteLine($"Battery    {b.Percent}% ({state}{rate}{time}{cap})");
        });
        Section("Brightness", () => Console.WriteLine($"Brightness {Brightness.Get()}%"));
        Section("Volume", PrintVolume);
    }

    private static void Section(string name, Action a)
    {
        try { a(); }
        catch (Exception e) { Console.WriteLine($"{name,-10} unavailable: {e.Message}"); }
    }

    private static void PrintTdp(TdpReading r)
    {
        Console.WriteLine($"TDP        {r.Limits}   [{r.Family}, table 0x{r.TableVersion:X}, {r.Backend}]");
        Console.WriteLine($"  live     stapm={F(r.StapmValue)}W fast={F(r.FastValue)}W slow={F(r.SlowValue)}W");
        Console.WriteLine($"  temp     tctl={F(r.TctlTemp)}C (limit {F(r.TctlLimit, "0")}C)");
    }

    private static string F(double? v, string fmt = "0.0") => v is double d ? d.ToString(fmt, CultureInfo.InvariantCulture) : "n/a";

    private static void PrintFan(FanReading f) =>
        Console.WriteLine($"Fan        {f.Rpm} rpm, duty {f.DutyPercent}% (raw {f.DutyRaw}), {(f.ManualControl ? "manual" : "auto (EC)")}, CPU {f.CpuTempC} C");

    private static void PrintPowerMode()
    {
        var g = PowerMode.GetOverlay();
        Console.WriteLine($"Power mode {PowerMode.Classify(g)} ({g})");
    }

    private static void PrintVolume()
    {
        var v = Volume.Get();
        Console.WriteLine($"Volume     {v.Percent}%{(v.Muted ? " (muted)" : "")}");
    }

    private static TdpLimits ParseTdp(string[] a)
    {
        if (a.Length > 2 && !a[2].StartsWith("--"))
            return TdpLimits.All(ParseD(a[2]));
        double? s = OptD(a, "--stapm"), f = OptD(a, "--fast"), sl = OptD(a, "--slow");
        if (s is null && f is null && sl is null) throw new UsageException("tdp set <W> | tdp set --stapm W --fast W --slow W");
        using var t = new TdpController();
        var cur = t.ReadLimits();
        return new TdpLimits(s ?? cur.Stapm, f ?? cur.Fast, sl ?? cur.Slow);
    }

    private static uint ParseU(string s) =>
        uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : throw new UsageException($"'{s}' is not a number");

    private static double ParseD(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : throw new UsageException($"'{s}' is not a number");

    private static string? OptS(string[] a, string name)
    {
        int i = Array.IndexOf(a, name);
        return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
    }

    private static uint? Opt(string[] a, string name) => OptS(a, name) is string s ? ParseU(s) : null;
    private static double? OptD(string[] a, string name) => OptS(a, name) is string s ? ParseD(s) : null;
}
