using System.IO;

namespace HangHid;

/// <summary>
/// Egyszerű napló: a UI-nak az utolsó 200 sor, és fájlba is:
/// %LocalAppData%\HangHid\hanghid.log (minden indításkor újrakezdi).
/// </summary>
internal static class Log
{
    private static readonly object Gate = new();
    private static readonly LinkedList<string> Lines = new();
    private static StreamWriter? file;
    private static bool fileFailed;

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HangHid", "hanghid.log");

    /// <summary>Új sor érkezett – bármelyik szálról jöhet!</summary>
    public static event Action<string>? LineAdded;

    public static void Write(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        lock (Gate)
        {
            Lines.AddLast(line);
            while (Lines.Count > 200) Lines.RemoveFirst();
            WriteToFile(line);
        }
        System.Diagnostics.Debug.WriteLine(line);
        LineAdded?.Invoke(line);
    }

    private static void WriteToFile(string line)
    {
        if (fileFailed) return;
        try
        {
            if (file == null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                file = new StreamWriter(FilePath, append: false) { AutoFlush = true };
            }
            file.WriteLine(line);
        }
        catch
        {
            fileFailed = true; // pl. egy másik példány fogja a fájlt – nem kritikus
        }
    }

    public static string[] Snapshot()
    {
        lock (Gate) return Lines.ToArray();
    }
}
