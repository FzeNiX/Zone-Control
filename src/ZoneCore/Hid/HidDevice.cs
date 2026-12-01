using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ZoneCore.Hid;

public sealed record HidInfo(string Path, ushort Vid, ushort Pid, ushort UsagePage, ushort Usage,
    int InputLength, int OutputLength, int FeatureLength);

/// <summary>Minimal Windows HID access (SetupAPI + hid.dll). Opens shared, so other apps can keep the device open.</summary>
public sealed partial class HidDevice : IDisposable
{
    private readonly SafeFileHandle _handle;
    private readonly FileStream _stream;
    public HidInfo Info { get; }

    private HidDevice(SafeFileHandle h, HidInfo info)
    {
        _handle = h;
        Info = info;
        _stream = new FileStream(h, FileAccess.ReadWrite, 0, isAsync: true);
    }

    /// <summary>All HID interfaces whose path matches <paramref name="pathFilter"/> (case-insensitive substrings, all must match).</summary>
    public static List<HidInfo> Enumerate(params string[] pathFilter)
    {
        var result = new List<HidInfo>();
        HidD_GetHidGuid(out var guid);
        IntPtr set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == new IntPtr(-1)) return result;
        try
        {
            var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref ifData); i++)
            {
                string? path = GetPath(set, ref ifData);
                if (path == null) continue;
                if (pathFilter.Any(f => path.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0)) continue;
                var info = Query(path);
                if (info != null) result.Add(info);
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return result;
    }

    public static HidDevice Open(HidInfo info)
    {
        var h = CreateFile(info.Path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero,
            OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (h.IsInvalid) throw new ZoneException($"Cannot open HID device (error {Marshal.GetLastWin32Error()}).");
        return new HidDevice(h, info);
    }

    /// <summary>Discards input reports already queued for this handle.</summary>
    public void Flush() => HidD_FlushQueue(_handle);

    public void Write(byte[] report)
    {
        if (report.Length != Info.OutputLength) throw new ArgumentException($"Output report must be {Info.OutputLength} bytes.");
        using var cts = new CancellationTokenSource(1000);
        _stream.WriteAsync(report, 0, report.Length, cts.Token).GetAwaiter().GetResult();
    }

    /// <summary>Reads one input report, or null on timeout.</summary>
    public byte[]? Read(int timeoutMs)
    {
        var buf = new byte[Info.InputLength];
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            int n = _stream.ReadAsync(buf, 0, buf.Length, cts.Token).GetAwaiter().GetResult();
            return n > 0 ? buf : null;
        }
        catch (OperationCanceledException) { return null; }
    }

    public void Dispose()
    {
        _stream.Dispose();
        _handle.Dispose();
    }

    private static HidInfo? Query(string path)
    {
        // Access 0: query attributes without needing read/write rights (works even if another process opened it exclusively).
        using var h = CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var attr = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
        if (!HidD_GetAttributes(h, ref attr)) return null;
        if (!HidD_GetPreparsedData(h, out var pp)) return null;
        try
        {
            if (HidP_GetCaps(pp, out var caps) != HIDP_STATUS_SUCCESS) return null;
            return new HidInfo(path, attr.VendorID, attr.ProductID, caps.UsagePage, caps.Usage,
                caps.InputReportByteLength, caps.OutputReportByteLength, caps.FeatureReportByteLength);
        }
        finally { HidD_FreePreparsedData(pp); }
    }

    private static string? GetPath(IntPtr set, ref SP_DEVICE_INTERFACE_DATA ifData)
    {
        SetupDiGetDeviceInterfaceDetail(set, ref ifData, IntPtr.Zero, 0, out int size, IntPtr.Zero);
        if (size <= 0) return null;
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.WriteInt32(buf, 8); // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W on x64
            if (!SetupDiGetDeviceInterfaceDetail(set, ref ifData, buf, size, out _, IntPtr.Zero)) return null;
            return Marshal.PtrToStringUni(buf + 4);
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    // ── native ──
    private const uint DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;
    private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;
    private const int HIDP_STATUS_SUCCESS = 0x00110000;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID, ProductID, VersionNumber; }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
            NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
            NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] private static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
    [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr pp);
    [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr pp);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr pp, out HIDP_CAPS caps);
    [DllImport("hid.dll")] private static extern bool HidD_FlushQueue(SafeFileHandle h);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid g, uint index, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr devInfo);
    [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
}
