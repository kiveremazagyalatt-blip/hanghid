using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using NAudio.CoreAudioApi;

namespace HangHid;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;
        Console.WriteLine("=== HangHíd – PC oldal ===");
        Console.WriteLine("PC hang → telefon → Bluetooth fülhallgató, telefon mikrofon → PC");
        Console.WriteLine();

        bool setup = args.Contains("--setup", StringComparer.OrdinalIgnoreCase);
        var settings = Settings.Load();

        using var enumerator = new MMDeviceEnumerator();
        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
        if (devices.Count == 0)
        {
            Console.WriteLine("Nem található egyetlen hangkimenet sem.");
            return 1;
        }

        var defaultOut = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);

        // 1) Melyik kimenet hangját küldjük a telefonra?
        MMDevice? capture = setup ? null : devices.FirstOrDefault(d => d.ID == settings.CaptureDeviceId);
        if (capture == null)
        {
            var suggested = devices.FirstOrDefault(d => d.ID == defaultOut.ID);
            capture = PickDevice(devices,
                "Melyik hangkimenet hangját küldjem a telefonra? (általában az alapértelmezett)",
                suggested, allowNone: false)!;
        }

        // 2) Hova menjen a telefon mikrofonja? (VB-Audio Virtual Cable "CABLE Input")
        MMDevice? micOut = null;
        bool micChosenBefore = !setup && settings.MicDeviceId != null;
        if (micChosenBefore && settings.MicDeviceId != "")
            micOut = devices.FirstOrDefault(d => d.ID == settings.MicDeviceId);
        if (setup || !micChosenBefore || (settings.MicDeviceId != "" && micOut == null))
        {
            var cable = devices.FirstOrDefault(d => d.FriendlyName.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase));
            if (cable == null)
            {
                Console.WriteLine();
                Console.WriteLine("Nem találom a VB-Audio Virtual Cable-t (\"CABLE Input\").");
                Console.WriteLine("A telefon mikrofonjához telepítsd ingyen: https://vb-audio.com/Cable/  (utána indítsd újra a gépet és ezt a programot)");
            }
            micOut = PickDevice(devices,
                "Hova játsszam le a telefon mikrofonját? (\"CABLE Input\" – így a \"CABLE Output\" lesz a mikrofonod)",
                cable, allowNone: true);
        }

        settings.CaptureDeviceId = capture.ID;
        settings.MicDeviceId = micOut?.ID ?? "";
        settings.Save();

        Console.WriteLine();
        Console.WriteLine($"PC hang forrása:     {capture.FriendlyName}");
        Console.WriteLine($"Mikrofon kimenete:   {micOut?.FriendlyName ?? "(kikapcsolva)"}");
        if (micOut != null && micOut.ID == capture.ID)
            Console.WriteLine("FIGYELEM: a kettő ugyanaz az eszköz – a mikrofonod visszhangozni fog a fülhallgatóban!");
        if (defaultOut.FriendlyName.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase))
            Console.WriteLine("FIGYELEM: a Windows alapértelmezett kimenete a CABLE Input – állítsd vissza a hangszóródra/fülhallgatódra!");
        Console.WriteLine("(Eszközök újraválasztása: indítsd a programot --setup kapcsolóval.)");

        Console.WriteLine();
        Console.WriteLine("Ezt a címet írd be a telefonon (vagy nyomj a Keresés gombra):");
        foreach (var ip in LocalIPv4Addresses())
            Console.WriteLine($"    {ip}");
        Console.WriteLine($"UDP port: {Protocol.Port}  (ha a Windows tűzfal rákérdez, engedélyezd a Magánhálózaton)");
        Console.WriteLine();

        MicSink? mic = null;
        LoopbackSource? source = null;
        BridgeServer? server = null;
        try
        {
            if (micOut != null)
                mic = new MicSink(micOut);

            server = new BridgeServer(mic);
            source = new LoopbackSource(capture);
            source.FrameReady += server.SendPcFrame;
            source.Start();
            Log.Write($"PC hang felvétele elindult ({source.FormatDescription}).");
            Log.Write("Várakozás a telefonra… (kilépés: Ctrl+C)");

            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

            var srv = server;
            using var timer = new Timer(_ =>
            {
                try { Console.Title = srv.Tick(); } catch { /* nem kritikus */ }
            }, null, 1000, 1000);

            server.RunAsync(cts.Token).GetAwaiter().GetResult();
            Log.Write("Kilépés…");
            return 0;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            Console.WriteLine($"A {Protocol.Port}-es port foglalt – fut már a program egy másik ablakban?");
            return 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Hiba: {ex.Message}");
            return 1;
        }
        finally
        {
            source?.Dispose();
            server?.Dispose();
            mic?.Dispose();
        }
    }

    private static MMDevice? PickDevice(List<MMDevice> devices, string title, MMDevice? suggested, bool allowNone)
    {
        Console.WriteLine();
        Console.WriteLine(title);
        if (allowNone)
            Console.WriteLine("  [0] Nincs (mikrofon továbbítás kikapcsolva)");
        for (int i = 0; i < devices.Count; i++)
        {
            string mark = suggested != null && devices[i].ID == suggested.ID ? "   <- ajánlott" : "";
            Console.WriteLine($"  [{i + 1}] {devices[i].FriendlyName}{mark}");
        }

        Console.Write(suggested != null ? "Válassz számot (Enter = ajánlott): " : "Válassz számot: ");
        while (true)
        {
            string? line = Console.ReadLine();
            if (line == null) return suggested;
            line = line.Trim();
            if (line.Length == 0 && suggested != null) return suggested;
            if (int.TryParse(line, out int n))
            {
                if (n == 0 && allowNone) return null;
                if (n >= 1 && n <= devices.Count) return devices[n - 1];
            }
            Console.Write("Érvénytelen, próbáld újra: ");
        }
    }

    private static IEnumerable<string> LocalIPv4Addresses()
    {
        var result = new List<string>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var addr in ni.GetIPProperties().UnicastAddresses)
            {
                if (addr.Address.AddressFamily == AddressFamily.InterNetwork)
                    result.Add($"{addr.Address,-16} ({ni.Name})");
            }
        }
        return result.Count > 0 ? result : new List<string> { "(nem található hálózati cím)" };
    }
}

internal static class Log
{
    private static readonly object Gate = new();

    public static void Write(string message)
    {
        lock (Gate)
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {message}");
    }
}

internal sealed class Settings
{
    public string? CaptureDeviceId { get; set; }

    /// <summary>null = még nem választott; "" = kikapcsolva.</summary>
    public string? MicDeviceId { get; set; }

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "hanghid-settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { /* sérült fájl – újrakezdjük */ }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* nem kritikus */ }
    }
}
