using System.IO;
using System.Text.Json;

namespace HangHid;

/// <summary>Beállítások: %AppData%\HangHid\settings.json</summary>
internal sealed class AppSettings
{
    /// <summary>Melyik kimenet hangját küldje a telefonra (null = alapértelmezett, nem-virtuális kimenet).</summary>
    public string? SourceDeviceId { get; set; }

    /// <summary>Hova játssza a mikrofont. null = automatikus (CABLE Input), "" = kikapcsolva.</summary>
    public string? MicDeviceId { get; set; }

    public float PcGain { get; set; } = 1f;
    public float MicGain { get; set; } = 1f;
    public bool NoiseSuppression { get; set; } = true;
    public float NoiseStrength { get; set; } = 1f;
    public bool VoiceGate { get; set; }
    public bool MicMuted { get; set; }
    public int MicBufferMs { get; set; } = 80;
    public bool StartWithWindows { get; set; }
    public bool HotkeyEnabled { get; set; } = true;

    private static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HangHid");
    private static string FilePath => Path.Combine(Dir, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch (Exception ex)
        {
            Log.Write($"A beállítások nem olvashatók, alapértékekkel indulok ({ex.Message}).");
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Log.Write($"A beállítások mentése nem sikerült: {ex.Message}");
        }
    }
}
