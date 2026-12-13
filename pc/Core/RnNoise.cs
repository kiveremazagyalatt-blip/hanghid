using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace HangHid;

/// <summary>
/// RNNoise (Xiph.org, BSD licenc) – neurális hálós zajszűrő.
/// 48 kHz, 480 mintás (10 ms) kereteken dolgozik, pont amilyeneket a telefon küld.
/// A natív könyvtár: native/rnnoise.dll (forrás: github.com/xiph/rnnoise v0.1.1).
/// </summary>
internal static class RnNoise
{
    private const string Lib = "rnnoise";

    static RnNoise()
    {
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(RnNoise).Assembly, Resolve);
        }
        catch (InvalidOperationException)
        {
            // már be van állítva
        }
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (name != Lib) return IntPtr.Zero;

        var candidates = new List<string> { Path.Combine(AppContext.BaseDirectory, "rnnoise.dll") };
        var exeDir = Path.GetDirectoryName(Environment.ProcessPath);
        if (exeDir != null) candidates.Add(Path.Combine(exeDir, "rnnoise.dll"));

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
                return handle;
        }
        return IntPtr.Zero; // alapértelmezett keresés (pl. librnnoise.so teszteléshez)
    }

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr rnnoise_create(IntPtr model);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void rnnoise_destroy(IntPtr state);

    /// <summary>480 minta be/ki, 16 bites skálán (-32768..32767). Visszatérés: beszéd valószínűsége (0..1).</summary>
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern float rnnoise_process_frame(IntPtr state, float[] output, float[] input);
}
