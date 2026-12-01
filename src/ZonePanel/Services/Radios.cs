using Windows.Devices.Radios;

namespace ZonePanel.Services;

/// <summary>Wi-Fi and Bluetooth on/off through Windows.Devices.Radios (same switches as Windows Quick Settings).</summary>
public sealed class Radios
{
    private Radio? _wifi, _bt;

    public event Action? Changed;

    public bool HasWifi => _wifi != null;
    public bool HasBluetooth => _bt != null;
    public bool WifiOn => _wifi?.State == RadioState.On;
    public bool BluetoothOn => _bt?.State == RadioState.On;

    public async Task InitAsync()
    {
        try
        {
            await Radio.RequestAccessAsync();
            foreach (var r in await Radio.GetRadiosAsync())
            {
                if (r.Kind == RadioKind.WiFi && _wifi == null) _wifi = r;
                else if (r.Kind == RadioKind.Bluetooth && _bt == null) _bt = r;
            }
            if (_wifi != null) _wifi.StateChanged += (_, _) => Changed?.Invoke();
            if (_bt != null) _bt.StateChanged += (_, _) => Changed?.Invoke();
        }
        catch (Exception) { /* no radio API (e.g. service session) */ }
        Changed?.Invoke();
    }

    public Task<bool> SetWifiAsync(bool on) => Set(_wifi, on);
    public Task<bool> SetBluetoothAsync(bool on) => Set(_bt, on);

    private static async Task<bool> Set(Radio? r, bool on)
    {
        if (r == null) return false;
        var res = await r.SetStateAsync(on ? RadioState.On : RadioState.Off);
        return res == RadioAccessStatus.Allowed;
    }
}
