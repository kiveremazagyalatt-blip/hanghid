namespace HangHid;

/// <summary>Egyszerű napló a UI-nak (utolsó 200 sor).</summary>
internal static class Log
{
    private static readonly object Gate = new();
    private static readonly LinkedList<string> Lines = new();

    /// <summary>Új sor érkezett – bármelyik szálról jöhet!</summary>
    public static event Action<string>? LineAdded;

    public static void Write(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        lock (Gate)
        {
            Lines.AddLast(line);
            while (Lines.Count > 200) Lines.RemoveFirst();
        }
        System.Diagnostics.Debug.WriteLine(line);
        LineAdded?.Invoke(line);
    }

    public static string[] Snapshot()
    {
        lock (Gate) return Lines.ToArray();
    }
}
