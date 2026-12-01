using System.Text.Json;
using ZoneCore;
using ZoneCore.Ec;

namespace ZoneService;

public enum FanMode { Auto, Fixed, Curve }

/// <summary>
/// Fan owner. Auto = the EC's own curve (nothing written). Fixed = constant duty. Curve = duty from CPU temperature
/// (linear between points, falls by at most 5 %/step so the fan does not pulse).
/// Safety: control goes back to the EC on stop, suspend, shutdown, three failed reads in a row, or any error while
/// writing; at ≥ 85 °C ZoneEc raises the duty to at least 80 %.
/// Settings persist in %ProgramData%\ZoneControl\fan.json.
/// </summary>
internal sealed class FanReader : IDisposable
{
    public sealed class FanSettings
    {
        public FanMode Mode { get; set; } = FanMode.Auto;
        public int FixedDuty { get; set; } = 50;
        /// <summary>(°C, %) points, ascending temperature.</summary>
        public int[][] Curve { get; set; } = { new[] { 45, 0 }, new[] { 55, 30 }, new[] { 65, 45 }, new[] { 75, 65 }, new[] { 85, 85 }, new[] { 90, 100 } };
        public int IntervalMs { get; set; } = 2000;
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
    private readonly object _gate = new();
    private readonly string _path = Path.Combine(Log.Dir, "fan.json");
    private ZoneEc? _ec;
    private string? _lastError;
    private FanSettings _s = new();
    private Timer? _timer;
    private int _failures, _lastDuty = -1;
    private bool _suspended;

    public FanSettings Settings { get { lock (_gate) return _s; } }

    public void Start()
    {
        try { if (File.Exists(_path)) _s = JsonSerializer.Deserialize<FanSettings>(File.ReadAllText(_path), Json) ?? new(); }
        catch (Exception e) { Log.Write("fan.json unreadable, using auto: " + e.Message); _s = new(); }
        Log.Write($"Fan start: mode={_s.Mode} fixed={_s.FixedDuty}%");
        _timer = new Timer(_ => Tick(), null, 1000, Math.Max(1000, _s.IntervalMs));
    }

    public (FanReading? fan, string? error) Read()
    {
        lock (_gate)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    _ec ??= ZoneEc.Open();
                    var f = _ec.ReadFan();
                    _lastError = null;
                    return (f, null);
                }
                catch (Exception e)
                {
                    _ec?.Dispose();
                    _ec = null;
                    if (attempt == 1)
                    {
                        if (e.Message != _lastError) Log.Write("fan read failed: " + e.Message);
                        _lastError = e.Message;
                        return (null, e.Message);
                    }
                }
            }
            return (null, "unreachable");
        }
    }

    public void Set(FanMode mode, int? fixedDuty)
    {
        lock (_gate)
        {
            if (fixedDuty is int d)
            {
                if (d is < 0 or > 100) throw new ZoneException("Fan duty must be 0–100 %.");
                _s.FixedDuty = d;
            }
            _s.Mode = mode;
            Save();
            _lastDuty = -1;
            Log.Write($"fan mode {mode}" + (mode == FanMode.Fixed ? $" {_s.FixedDuty}%" : ""));
            if (mode == FanMode.Auto) HandBack("client request");
        }
        Tick();
    }

    /// <summary>Suspend/stop: always give control back to the EC first.</summary>
    public void OnSuspend() { lock (_gate) { _suspended = true; HandBack("suspend"); } }
    public void OnResume() { lock (_gate) { _suspended = false; _lastDuty = -1; DropEc(); } }

    private void Tick()
    {
        lock (_gate)
        {
            if (_suspended || _s.Mode == FanMode.Auto) return;
            try
            {
                _ec ??= ZoneEc.Open();
                int temp = _ec.ReadFan().CpuTempC;
                int target = _s.Mode == FanMode.Fixed ? _s.FixedDuty : FromCurve(temp);
                if (_s.Mode == FanMode.Curve && _lastDuty >= 0 && target < _lastDuty) target = Math.Max(target, _lastDuty - 5);
                int applied = _ec.SetManualDuty(target);
                if (applied != _lastDuty) { _lastDuty = applied; }
                _failures = 0;
            }
            catch (Exception e)
            {
                DropEc();
                if (++_failures >= 3)
                {
                    Log.Write($"fan control failed 3x ({e.Message}); back to EC auto");
                    _s.Mode = FanMode.Auto;
                    HandBack("errors");
                    _failures = 0;
                }
            }
        }
    }

    private int FromCurve(int temp)
    {
        var pts = _s.Curve.Where(p => p.Length == 2).OrderBy(p => p[0]).ToArray();
        if (pts.Length == 0) return 100;
        if (temp <= pts[0][0]) return Math.Clamp(pts[0][1], 0, 100);
        for (int i = 1; i < pts.Length; i++)
        {
            if (temp <= pts[i][0])
            {
                double t = (temp - pts[i - 1][0]) / (double)(pts[i][0] - pts[i - 1][0]);
                return Math.Clamp((int)Math.Round(pts[i - 1][1] + t * (pts[i][1] - pts[i - 1][1])), 0, 100);
            }
        }
        return Math.Clamp(pts[^1][1], 0, 100);
    }

    private void HandBack(string why)
    {
        try
        {
            _ec ??= ZoneEc.Open();
            _ec.SetAuto();
            Log.Write($"fan back to EC auto ({why})");
        }
        catch (Exception e) { Log.Write($"fan hand-back failed ({why}): {e.Message}"); DropEc(); }
        _lastDuty = -1;
    }

    private void DropEc() { _ec?.Dispose(); _ec = null; }

    private void Save()
    {
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_s, Json));
        File.Move(tmp, _path, overwrite: true);
    }

    public void Dispose()
    {
        _timer?.Dispose();
        lock (_gate)
        {
            if (_s.Mode != FanMode.Auto) HandBack("service stop");
            DropEc();
        }
    }
}
