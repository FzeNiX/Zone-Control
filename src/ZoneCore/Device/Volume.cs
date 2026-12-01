using System.Runtime.InteropServices;

namespace ZoneCore.Device;

public sealed record VolumeInfo(int Percent, bool Muted, string DeviceId);

public enum AudioFlow { Render = 0, Capture = 1 }

/// <summary>Master volume of the default render (speaker) or capture (microphone) endpoint, via Core Audio IAudioEndpointVolume.</summary>
public static class Volume
{
    public static VolumeInfo Get(AudioFlow flow = AudioFlow.Render)
    {
        var (ep, id) = Open(flow);
        try
        {
            Marshal.ThrowExceptionForHR(ep.GetMasterVolumeLevelScalar(out float level));
            Marshal.ThrowExceptionForHR(ep.GetMute(out bool muted));
            return new VolumeInfo((int)Math.Round(level * 100), muted, id);
        }
        finally { Marshal.ReleaseComObject(ep); }
    }

    public static void Set(int? percent, bool? mute = null, AudioFlow flow = AudioFlow.Render)
    {
        if (percent is < 0 or > 100) throw new ZoneException("Volume must be 0–100.");
        var (ep, _) = Open(flow);
        try
        {
            var ctx = Guid.Empty;
            if (percent is int p) Marshal.ThrowExceptionForHR(ep.SetMasterVolumeLevelScalar(p / 100f, ref ctx));
            if (mute is bool m) Marshal.ThrowExceptionForHR(ep.SetMute(m, ref ctx));
        }
        finally { Marshal.ReleaseComObject(ep); }
    }

    private static (IAudioEndpointVolume, string) Open(AudioFlow flow)
    {
        IMMDeviceEnumerator? en = null;
        IMMDevice? dev = null;
        try
        {
            en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            int hr = en.GetDefaultAudioEndpoint((int)flow, 1 /*eMultimedia*/, out dev);
            if (hr != 0 || dev is null) throw new ZoneException($"No default audio {(flow == AudioFlow.Capture ? "input" : "output")} device (0x{hr:X8}).");
            Marshal.ThrowExceptionForHR(dev.GetId(out string id));
            var iid = typeof(IAudioEndpointVolume).GUID;
            Marshal.ThrowExceptionForHR(dev.Activate(ref iid, 0x17 /*CLSCTX_ALL*/, IntPtr.Zero, out object o));
            return ((IAudioEndpointVolume)o, id);
        }
        finally
        {
            if (dev != null) Marshal.ReleaseComObject(dev);
            if (en != null) Marshal.ReleaseComObject(en);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid ctx);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid ctx);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
