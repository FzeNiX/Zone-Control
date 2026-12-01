using ZoneCore.Ec;

namespace ZoneService;

/// <summary>Read-only fan/temperature from the EC via PawnIO. Keeps the module loaded; reopens once on failure.</summary>
internal sealed class FanReader : IDisposable
{
    private readonly object _gate = new();
    private ZoneEc? _ec;
    private string? _lastError;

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

    public void Dispose()
    {
        lock (_gate) { _ec?.Dispose(); _ec = null; }
    }
}
