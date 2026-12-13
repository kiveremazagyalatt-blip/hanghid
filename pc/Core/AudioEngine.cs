using NAudio.CoreAudioApi;

namespace HangHid;

/// <summary>
/// Összefogja a hálózatot (BridgeServer), a PC hang felvételét (LoopbackSource),
/// a mikrofon feldolgozását (MicProcessor) és lejátszását (MicSink).
/// A UI csak ezzel beszél.
/// </summary>
internal sealed class AudioEngine : IDisposable
{
    private readonly object gate = new();
    private readonly BridgeServer server;
    private readonly CancellationTokenSource cts = new();
    private volatile LoopbackSource? source;
    private volatile MicSink? sink;

    public AppSettings Settings { get; }
    public MicProcessor Mic { get; } = new();
    public EchoDetector Echo { get; } = new();

    public DeviceInfo? SourceDevice { get; private set; }
    public DeviceInfo? MicOutputDevice { get; private set; }
    public string? SourceError { get; private set; }
    public string? MicOutputError { get; private set; }

    /// <summary>A mikrofon némítása megváltozott (bárhonnan: UI, tálca, gyorsbillentyű).</summary>
    public event Action<bool>? MuteChanged;

    public AudioEngine(AppSettings settings)
    {
        Settings = settings;
        server = new BridgeServer { MicFrameReceived = OnMicFrame };

        Mic.Gain = settings.MicGain;
        Mic.NoiseSuppression = settings.NoiseSuppression;
        Mic.NoiseStrength = settings.NoiseStrength;
        Mic.VoiceGate = settings.VoiceGate;
        Mic.Muted = settings.MicMuted;
    }

    public void Start()
    {
        _ = Task.Run(() => server.RunAsync(cts.Token));
        OpenDevices();
        Log.Write("HangHíd elindult, várakozás a telefonra…");
    }

    /// <summary>(Újra)nyitja a hangeszközöket a beállítások alapján.</summary>
    public void OpenDevices()
    {
        lock (gate)
        {
            CloseDevices();
            var devices = AudioDevices.RenderDevices();

            SourceDevice = AudioDevices.ResolveSource(Settings.SourceDeviceId, devices);
            MicOutputDevice = AudioDevices.ResolveMicOutput(Settings.MicDeviceId, devices);

            using var en = new MMDeviceEnumerator();

            if (SourceDevice != null)
            {
                try
                {
                    var src = new LoopbackSource(en.GetDevice(SourceDevice.Id)) { Gain = Settings.PcGain };
                    src.FrameReady += server.SendPcFrame;
                    src.RmsTap = Echo.AddPc;
                    src.Start();
                    source = src;
                    Log.Write($"PC hang forrása: {SourceDevice.Name} ({src.FormatDescription})");
                }
                catch (Exception ex)
                {
                    SourceError = ex.Message;
                    Log.Write($"A PC hang felvétele nem indult el: {ex.Message}");
                }
            }

            if (MicOutputDevice != null)
            {
                try
                {
                    sink = new MicSink(en.GetDevice(MicOutputDevice.Id)) { TargetLatencyMs = Settings.MicBufferMs };
                    Log.Write($"Mikrofon kimenete: {MicOutputDevice.Name}");
                }
                catch (Exception ex)
                {
                    MicOutputError = ex.Message;
                    Log.Write($"A mikrofon kimenete nem nyitható meg: {ex.Message}");
                }
            }
        }
    }

    private void CloseDevices()
    {
        var src = source;
        source = null;
        if (src != null)
        {
            src.FrameReady -= server.SendPcFrame;
            src.Dispose();
        }

        var snk = sink;
        sink = null;
        snk?.Dispose();

        SourceError = null;
        MicOutputError = null;
    }

    private void OnMicFrame(byte[] buffer, int offset, int count)
    {
        Mic.Process(buffer, offset, count);
        Echo.AddMic(Mic.LastInputRms);
        sink?.Push(buffer, offset, count);
    }

    // ---- Beállítások (a UI hívja) ----

    public void SetSource(string id)
    {
        Settings.SourceDeviceId = id;
        Settings.Save();
        OpenDevices();
    }

    /// <summary>"" = mikrofon továbbítás kikapcsolva.</summary>
    public void SetMicOutput(string id)
    {
        Settings.MicDeviceId = id;
        Settings.Save();
        OpenDevices();
    }

    public void SetPcGain(float gain)
    {
        Settings.PcGain = gain;
        var src = source;
        if (src != null) src.Gain = gain;
    }

    public void SetMicGain(float gain)
    {
        Settings.MicGain = gain;
        Mic.Gain = gain;
    }

    public void SetNoiseSuppression(bool enabled)
    {
        Settings.NoiseSuppression = enabled;
        Mic.NoiseSuppression = enabled;
        Settings.Save();
    }

    public void SetVoiceGate(bool enabled)
    {
        Settings.VoiceGate = enabled;
        Mic.VoiceGate = enabled;
        Settings.Save();
    }

    public void SetNoiseStrength(float strength)
    {
        Settings.NoiseStrength = strength;
        Mic.NoiseStrength = strength;
    }

    public void SetMicBuffer(int ms)
    {
        Settings.MicBufferMs = ms;
        var snk = sink;
        if (snk != null) snk.TargetLatencyMs = ms;
    }

    public void SetMicMuted(bool muted)
    {
        if (Settings.MicMuted == muted) return;
        Settings.MicMuted = muted;
        Mic.Muted = muted;
        Settings.Save();
        Log.Write(muted ? "Mikrofon némítva." : "Mikrofon bekapcsolva.");
        MuteChanged?.Invoke(muted);
    }

    public void ToggleMute() => SetMicMuted(!Settings.MicMuted);

    // ---- Állapot (a UI olvassa) ----

    public float TakePcLevel() => source?.Meter.Take() ?? 0f;

    public float TakeMicLevel() => Mic.Meter.Take();

    public BridgeStats Tick() => server.Tick();

    public void Dispose()
    {
        cts.Cancel();
        lock (gate) CloseDevices();
        server.Dispose();
        Mic.Dispose();
        Settings.Save();
    }
}
