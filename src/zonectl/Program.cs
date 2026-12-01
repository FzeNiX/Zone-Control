using System.Globalization;
using ZoneCore;
using ZoneCore.Device;
using ZoneCore.Power;

namespace ZoneCtl;

internal static class Program
{
    private const string Usage = """
        zonectl - ZOTAC ZONE control (phase 0)

          status                              all readings
          tdp get                             STAPM/fast/slow limits + live values (admin)
          tdp set <W>                         set stapm=fast=slow (8-28 W; 28-30 needs --force)
          tdp set --stapm W --fast W --slow W
          epp get | epp set <0-100> [--ac N] [--dc N]
          powermode get | powermode set efficiency|balanced|performance
          brightness [get] | brightness set <0-100>
          volume [get] | volume set <0-100> | volume mute | volume unmute
          saved                               originals stored before first change
          restore [all|tdp|epp|powermode|brightness|volume]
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
                using (var t = new TdpController()) PrintTdp(t.Read());
                return 0;
            case "tdp" when sub == "set":
            {
                var limits = ParseTdp(a);
                bool force = a.Contains("--force");
                foreach (var w in new[] { limits.Stapm, limits.Fast, limits.Slow })
                    if (w > 28 && !force) throw new UsageException($"{w} W > 28 W; add --force (hard max {TdpController.MaxWatts} W).");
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
                if (keys?.FirstOrDefault(k => !ZoneSettings.AllKeys.Contains(k)) is string bad) throw new UsageException($"unknown key '{bad}'");
                var lines = settings.Restore(keys);
                if (lines.Count == 0) Console.WriteLine("Nothing to restore.");
                foreach (var l in lines) Console.WriteLine(l);
                return lines.Any(l => l.Contains("FAILED")) ? 1 : 0;
            }

            case "help" or "-h" or "--help" or "/?":
                Console.WriteLine(Usage);
                return 0;
            default:
                Console.Error.WriteLine(Usage);
                return 2;
        }
    }

    private static void Status()
    {
        Section("TDP", () => { using var t = new TdpController(); PrintTdp(t.Read()); });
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
        Console.WriteLine($"TDP        {r.Limits}   [{r.Family}, table 0x{r.TableVersion:X}]");
        Console.WriteLine($"  live     stapm={F(r.StapmValue)}W fast={F(r.FastValue)}W slow={F(r.SlowValue)}W");
        Console.WriteLine($"  temp     tctl={F(r.TctlTemp)}C (limit {F(r.TctlLimit, "0")}C)");
    }

    private static string F(double? v, string fmt = "0.0") => v is double d ? d.ToString(fmt, CultureInfo.InvariantCulture) : "n/a";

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
