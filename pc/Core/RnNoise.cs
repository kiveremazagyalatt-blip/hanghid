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

        var extracted = ExtractEmbedded();
        if (extracted != null && NativeLibrary.TryLoad(extracted, out var embeddedHandle))
            return embeddedHandle;

        return IntPtr.Zero; // alapértelmezett keresés (pl. librnnoise.so teszteléshez)
    }

    /// <summary>Az exe-be ágyazott rnnoise.dll kicsomagolása a %LocalAppData%\HangHid\native mappába.</summary>
    private static string? ExtractEmbedded()
    {
        try
        {
            using var stream = typeof(RnNoise).Assembly.GetManifestResourceStream("rnnoise.dll");
            if (stream == null) return null;

            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HangHid", "native");
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, $"rnnoise-{stream.Length}.dll");

            if (!File.Exists(target) || new FileInfo(target).Length != stream.Length)
            {
                string temp = $"{target}.{Environment.ProcessId}.tmp";
                using (var file = File.Create(temp))
                    stream.CopyTo(file);
                File.Move(temp, target, true);
            }
            return target;
        }
        catch (Exception ex)
        {
            Log.Write($"A rnnoise.dll kicsomagolása nem sikerült: {ex.Message}");
            return null;
        }
    }

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr rnnoise_create(IntPtr model);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void rnnoise_destroy(IntPtr state);

    /// <summary>480 minta be/ki, 16 bites skálán (-32768..32767). Visszatérés: beszéd valószínűsége (0..1).</summary>
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    public static extern float rnnoise_process_frame(IntPtr state, float[] output, float[] input);
}
