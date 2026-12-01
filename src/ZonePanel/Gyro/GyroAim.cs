using System.Diagnostics;
using System.Runtime.InteropServices;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using Windows.Devices.Sensors;
using ZoneCore;
using ZoneCore.Ipc;
using ZonePanel.Native;

namespace ZonePanel.Gyro;

public sealed class GyroSettings
{
    /// <summary>Start the virtual pad (and hide the physical one) when the panel starts.</summary>
    public bool Enabled { get; set; }
    /// <summary>What turns gyro on: LT (L2), RT, LB, RB, always.</summary>
    public string Activation { get; set; } = "LT";
    /// <summary>Trigger travel (0–1) that counts as "held".</summary>
    public double TriggerThreshold { get; set; } = 0.25;
    /// <summary>Full stick deflection at this many degrees per second of rotation (lower = more sensitive).</summary>
    public double FullScaleDps { get; set; } = 120;
    /// <summary>Vertical sensitivity relative to horizontal.</summary>
    public double VerticalRatio { get; set; } = 0.8;
    /// <summary>Minimum stick output once gyro moves (jumps over the game's own dead zone), 0–0.5.</summary>
    public double AntiDeadzone { get; set; } = 0.15;
    /// <summary>Rotation below this (°/s) is ignored (sensor noise / hand tremor).</summary>
    public double NoiseDps { get; set; } = 1.0;
    /// <summary>Which sensor axis turns the camera left/right: "y" (turning the device like a steering wheel is "z").</summary>
    public string YawAxis { get; set; } = "y";
    public bool InvertX { get; set; }
    public bool InvertY { get; set; }
}

/// <summary>
/// Physical ZONE pad → virtual Xbox 360 pad (ViGEmBus), with gyro added to the right stick while the activation
/// trigger is held. The physical pad is hidden from games by ZoneService (HidHide) and visible to this process only;
/// ZoneService un-hides it automatically when this process exits. Rumble from games is forwarded to the physical pad.
/// </summary>
public sealed class GyroAim : IDisposable
{
    private readonly GyroSettings _s;
    private readonly Action<string> _log;
    private ViGEmClient? _client;
    private IXbox360Controller? _pad;
    private Gyrometer? _gyro;
    private Thread? _thread;
    private volatile bool _run;
    private int _physical = -1;
    private int _virtual = -1;

    // latest gyro reading, °/s (written by the sensor thread)
    private double _gx, _gy, _gz;
    private long _gyroSamples, _lastGyroTs;
    private Thread? _gyroThread;

    public bool Running => _run;
    public string Status { get; private set; } = "off";
    public long Loops, Submits;

    public GyroAim(GyroSettings s, Action<string> log) { _s = s; _log = log; }

    public void Start()
    {
        if (_run) return;
        var slots = XInput.ConnectedSlots();
        if (slots.Count == 0) throw new ZoneException("No XInput controller found.");
        _physical = slots[0];

        _client = new ViGEmClient();
        _pad = _client.CreateXbox360Controller();
        _pad.AutoSubmitReport = false;
        _pad.FeedbackReceived += (_, e) =>
        {
            try { XInput.SetVibration(_physical, (ushort)(e.LargeMotor * 257), (ushort)(e.SmallMotor * 257)); } catch { }
        };
        _pad.Connect();
        for (int i = 0; i < 20 && _virtual < 0; i++)
        {
            try { _virtual = _pad.UserIndex; } catch (Exception) { Thread.Sleep(50); }
        }
        if (_virtual == _physical) _log($"warning: virtual pad took slot {_virtual} which was the physical one");

        // Polled from the loop instead of ReadingChanged: events were not delivered reliably (1 event in 12 s in testing).
        _gyro = Gyrometer.GetDefault();
        if (_gyro != null)
        {
            _gyro.ReportInterval = Math.Max(_gyro.MinimumReportInterval, 10);
            // Both paths feed the same fields; whichever the platform delivers wins. Neither can stall the input loop.
            _gyro.ReadingChanged += (_, e) => StoreGyro(e.Reading);
        }
        else _log("no gyrometer: passthrough only");

        // Hide the physical pad from games; ZoneService undoes it if we die.
        try { ServiceClient.CallChecked(new ServiceRequest("pad.hide", Pid: Environment.ProcessId)); }
        catch (Exception e) { _log("could not hide the physical pad (games will see two controllers): " + e.Message); }

        _run = true;
        if (_gyro != null)
        {
            _gyroThread = new Thread(GyroPoll) { IsBackground = true, Name = "GyroPoll" };
            _gyroThread.Start();
        }
        _thread = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "GyroAim" };
        _thread.Start();
        Status = $"on (physical #{_physical}, virtual #{_virtual}, gyro {(_gyro != null ? "yes" : "no")})";
        _log("gyro aim " + Status);
    }

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);

    private void Loop()
    {
        timeBeginPeriod(1);
        uint lastPacket = uint.MaxValue;
        var sw = Stopwatch.StartNew();
        long lastSubmitTicks = 0;
        double fx = 0, fy = 0; // smoothed gyro stick contribution
        try
        {
            while (_run)
            {
                Loops++;
                var st = XInput.Get(_physical);
                if (st is not { } s) { Thread.Sleep(100); continue; }
                var g = s.Gamepad;

                bool active = _gyro != null && IsActive(g);
                double addX = 0, addY = 0;
                // Gyro values come from their own thread; stale data (> 100 ms) counts as no rotation.
                bool fresh = Stopwatch.GetTimestamp() - Interlocked.Read(ref _lastGyroTs) < Stopwatch.Frequency / 10;
                if (active && fresh)
                {
                    double yaw = _s.YawAxis.Equals("z", StringComparison.OrdinalIgnoreCase) ? _gz : _gy;
                    double pitch = _gx;
                    double tx = Shape(yaw) * (_s.InvertX ? 1 : -1);
                    double ty = Shape(pitch) * _s.VerticalRatio * (_s.InvertY ? -1 : 1);
                    fx += (tx - fx) * 0.5; fy += (ty - fy) * 0.5; // light smoothing
                    addX = fx; addY = fy;
                }
                else { fx = fy = 0; }

                long now = sw.ElapsedTicks;
                bool changed = s.PacketNumber != lastPacket;
                bool due = active && (now - lastSubmitTicks) > Stopwatch.Frequency / 250; // ≤ 4 ms while aiming
                if (changed || due)
                {
                    Submit(g, addX, addY);
                    lastPacket = s.PacketNumber;
                    lastSubmitTicks = now;
                    Submits++;
                }
                Thread.Sleep(1);
            }
        }
        catch (Exception e) { _log("gyro loop stopped: " + e.Message); Status = "error: " + e.Message; }
        finally { timeEndPeriod(1); }
    }

    private void StoreGyro(GyrometerReading r)
    {
        _gx = r.AngularVelocityX; _gy = r.AngularVelocityY; _gz = r.AngularVelocityZ;
        Interlocked.Exchange(ref _lastGyroTs, Stopwatch.GetTimestamp());
        Interlocked.Increment(ref _gyroSamples);
    }

    private void GyroPoll()
    {
        while (_run)
        {
            try { if (_gyro?.GetCurrentReading() is { } r) StoreGyro(r); }
            catch (Exception) { Thread.Sleep(100); }
            Thread.Sleep(4);
        }
    }

    private bool IsActive(XInput.GAMEPAD g) => _s.Activation.ToUpperInvariant() switch
    {
        "ALWAYS" => true,
        "RT" or "R2" => g.RightTrigger >= _s.TriggerThreshold * 255,
        "LB" or "L1" => (g.Buttons & XInput.LB) != 0,
        "RB" or "R1" => (g.Buttons & XInput.RB) != 0,
        _ => g.LeftTrigger >= _s.TriggerThreshold * 255, // LT / L2
    };

    /// <summary>°/s → stick fraction with noise gate and anti-dead-zone.</summary>
    private double Shape(double dps)
    {
        double a = Math.Abs(dps);
        if (a < _s.NoiseDps) return 0;
        double v = Math.Min(1, (a - _s.NoiseDps) / Math.Max(1, _s.FullScaleDps));
        v = _s.AntiDeadzone + (1 - _s.AntiDeadzone) * v;
        return Math.Sign(dps) * Math.Min(1, v);
    }

    private void Submit(XInput.GAMEPAD g, double addX, double addY)
    {
        var p = _pad!;
        p.SetButtonsFull((ushort)(g.Buttons & ~0x0800)); // bit 11 is unused in XUSB reports
        p.SetSliderValue(Xbox360Slider.LeftTrigger, g.LeftTrigger);
        p.SetSliderValue(Xbox360Slider.RightTrigger, g.RightTrigger);
        p.SetAxisValue(Xbox360Axis.LeftThumbX, g.ThumbLX);
        p.SetAxisValue(Xbox360Axis.LeftThumbY, g.ThumbLY);
        p.SetAxisValue(Xbox360Axis.RightThumbX, Add(g.ThumbRX, addX));
        p.SetAxisValue(Xbox360Axis.RightThumbY, Add(g.ThumbRY, addY));
        p.SubmitReport();
    }

    private static short Add(short raw, double add) =>
        (short)Math.Clamp(raw + add * 32767, -32768, 32767);

    public string Stats() => $"{Status}; loops {Loops}, submits {Submits}, gyro samples {Interlocked.Read(ref _gyroSamples)}, " +
                             $"gyro x={_gx:0.0} y={_gy:0.0} z={_gz:0.0} °/s";

    public void Stop()
    {
        if (!_run && _pad == null) return;
        _run = false;
        _thread?.Join(500);
        _gyroThread?.Join(3000);
        try { ServiceClient.Call(new ServiceRequest("pad.show")); } catch (Exception) { /* service un-hides when we exit anyway */ }
        try { XInput.SetVibration(_physical, 0, 0); } catch { }
        try { _pad?.Disconnect(); } catch { }
        _client?.Dispose();
        _pad = null; _client = null; _gyro = null;
        Status = "off";
        _log("gyro aim off");
    }

    public void Dispose() => Stop();
}
