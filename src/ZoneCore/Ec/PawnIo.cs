using System.Runtime.InteropServices;

namespace ZoneCore.Ec;

/// <summary>
/// PawnIO executor (https://pawnio.eu): a signed kernel driver that runs small signed modules.
/// Uses the installed PawnIOLib.dll (C:\Program Files\PawnIO) and a module blob shipped next to the executable
/// (see tools/fetch-pawnio-modules.ps1). Requires administrator rights.
/// </summary>
public sealed class PawnIo : IDisposable
{
    private IntPtr _h;

    private PawnIo(IntPtr h) => _h = h;

    public static PawnIo Load(string moduleFile)
    {
        EnsureLibrary();
        var path = Path.IsPathRooted(moduleFile) ? moduleFile : Path.Combine(AppContext.BaseDirectory, moduleFile);
        if (!File.Exists(path)) throw new ZoneException($"PawnIO module not found: {path} (run tools/fetch-pawnio-modules.ps1).");
        var blob = File.ReadAllBytes(path);
        Check(pawnio_open(out var h), "pawnio_open (PawnIO driver installed? admin rights?)");
        var io = new PawnIo(h);
        try { Check(pawnio_load(h, blob, (UIntPtr)blob.Length), $"pawnio_load({Path.GetFileName(path)})"); }
        catch { io.Dispose(); throw; }
        return io;
    }

    public ulong[] Execute(string fn, ulong[] input, int outCount)
    {
        var output = new ulong[Math.Max(outCount, 1)];
        Check(pawnio_execute(_h, fn, input, (UIntPtr)input.Length, output, (UIntPtr)outCount, out var written), fn);
        return output.AsSpan(0, Math.Min(outCount, (int)written)).ToArray();
    }

    public void Dispose()
    {
        if (_h != IntPtr.Zero) { pawnio_close(_h); _h = IntPtr.Zero; }
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new ZoneException($"PawnIO {what} failed (0x{hr:X8}).");
    }

    private static bool _resolverSet;

    /// <summary>PawnIOLib.dll lives in the PawnIO install folder, not on PATH.</summary>
    private static void EnsureLibrary()
    {
        if (_resolverSet) return;
        _resolverSet = true;
        NativeLibrary.SetDllImportResolver(typeof(PawnIo).Assembly, (name, asm, search) =>
        {
            if (name != Lib) return IntPtr.Zero;
            foreach (var dir in new[] { AppContext.BaseDirectory, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO") })
            {
                var p = Path.Combine(dir, Lib);
                if (File.Exists(p) && NativeLibrary.TryLoad(p, out var h)) return h;
            }
            throw new ZoneException("PawnIOLib.dll not found (install PawnIO from https://pawnio.eu).");
        });
    }

    private const string Lib = "PawnIOLib.dll";

    [DllImport(Lib)] private static extern int pawnio_open(out IntPtr handle);
    [DllImport(Lib)] private static extern int pawnio_load(IntPtr handle, byte[] blob, UIntPtr size);
    [DllImport(Lib)] private static extern int pawnio_close(IntPtr handle);
    [DllImport(Lib, CharSet = CharSet.Ansi)]
    private static extern int pawnio_execute(IntPtr handle, string name, ulong[] input, UIntPtr inSize, ulong[] output, UIntPtr outSize, out UIntPtr returnSize);
}
