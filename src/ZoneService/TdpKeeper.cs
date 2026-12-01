using System.Text.Json;
using ZoneCore;
using ZoneCore.Power;
using ZoneCore.State;

namespace ZoneService;

/// <summary>
/// Owns the APU power limits. When a desired TDP is set it is applied immediately, re-applied after resume,
/// and (with Enforce) re-applied whenever the SMU limits drift from it — e.g. firmware reset or other software.
/// The desired value survives restarts (%ProgramData%\ZoneControl\service.json).
/// </summary>
internal sealed class TdpKeeper : IDisposable
{
    private sealed class State
    {
        public double? DesiredTdp { get; set; }
        public bool Enforce { get; set; } = true;
        public int CheckSeconds { get; set; } = 10;
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _statePath = Path.Combine(Log.Dir, "service.json");
    private readonly ZoneSettings _settings = new(new RestoreStore(Path.Combine(Log.Dir, "restore.json")));
    private State _state = new();
    private Timer? _timer;

    public double? Desired { get { lock (_gate) return _state.DesiredTdp; } }
    public bool Enforce { get { lock (_gate) return _state.Enforce; } }

    public void Start()
    {
        Directory.CreateDirectory(Log.Dir);
        try
        {
            if (File.Exists(_statePath)) _state = JsonSerializer.Deserialize<State>(File.ReadAllText(_statePath)) ?? new();
        }
        catch (Exception e) { Log.Write("state file unreadable, using defaults: " + e.Message); }
        if (_state.DesiredTdp is double d && (d < TdpController.MinWatts || d > TdpController.MaxWatts)) _state.DesiredTdp = null;
        Log.Write($"TdpKeeper start: desired={_state.DesiredTdp?.ToString() ?? "none"} enforce={_state.Enforce} every {_state.CheckSeconds}s");
        Reapply("start");
        _timer = new Timer(_ => Check(), null, TimeSpan.FromSeconds(_state.CheckSeconds), TimeSpan.FromSeconds(Math.Max(2, _state.CheckSeconds)));
    }

    public TdpReading Read()
    {
        lock (_gate) return WithTdp(t => t.Read());
    }

    public void Set(double watts)
    {
        lock (_gate)
        {
            TdpController.Validate(TdpLimits.All(watts));
            // ZoneSettings captures the pre-service value once, so tdp.clear can put it back.
            _settings.SetTdp(TdpLimits.All(watts));
            _state.DesiredTdp = watts;
            Save();
            Log.Write($"TDP set to {watts} W (client request)");
        }
    }

    public IReadOnlyList<string> Clear()
    {
        lock (_gate)
        {
            _state.DesiredTdp = null;
            Save();
            DropController();
            var r = _settings.Restore(new[] { ZoneSettings.KeyTdp });
            Log.Write("TDP management cleared: " + string.Join(" | ", r));
            return r;
        }
    }

    public void OnResume()
    {
        Log.Write("resume detected");
        // The SMU may not accept writes for a moment after resume; try a few times.
        Task.Run(async () =>
        {
            foreach (var delay in new[] { 2000, 5000, 10000 })
            {
                await Task.Delay(delay);
                lock (_gate) DropController(); // handle may be stale after sleep
                Reapply("resume");
            }
        });
    }

    private void Check()
    {
        if (!Enforce || Desired is null) return;
        Reapply("check", onlyIfDrifted: true);
    }

    private void Reapply(string why, bool onlyIfDrifted = false)
    {
        lock (_gate)
        {
            if (_state.DesiredTdp is not double w) return;
            try
            {
                WithTdp(t =>
                {
                    var cur = t.ReadLimits();
                    bool drift = Math.Abs(cur.Stapm - w) > 0.5 || Math.Abs(cur.Fast - w) > 0.5 || Math.Abs(cur.Slow - w) > 0.5;
                    if (onlyIfDrifted && !drift) return 0;
                    t.Apply(TdpLimits.All(w));
                    if (drift) Log.Write($"TDP re-applied {w} W ({why}; was {cur})");
                    return 0;
                });
            }
            catch (Exception e) { Log.Write($"TDP apply failed ({why}): {e.Message}"); DropController(); }
        }
    }

    /// <summary>Short-lived controller per operation (see TdpController remarks: never keep the SMU table mapped).</summary>
    private static T WithTdp<T>(Func<TdpController, T> f)
    {
        using var t = new TdpController();
        return f(t);
    }

    private static void DropController() { }

    private void Save()
    {
        var tmp = _statePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_state, Json));
        File.Move(tmp, _statePath, overwrite: true);
    }

    public void Dispose()
    {
        _timer?.Dispose();
        lock (_gate) DropController();
    }
}
