using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace HangHid;

/// <summary>
/// Felveszi azt, ami a kiválasztott hangkimeneten szól (WASAPI loopback),
/// átalakítja 48 kHz / sztereó / 16 bitre, erősíti (boost + limiter),
/// és 10 ms-os keretekben adja tovább.
/// </summary>
internal sealed class LoopbackSource : IDisposable
{
    private const int FrameFloats = Protocol.FrameSamples * 2; // sztereó

    private static readonly Guid IeeeFloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    private readonly WasapiLoopbackCapture capture;
    private readonly BufferedWaveProvider buffer;
    private readonly ISampleProvider chain;
    private readonly float[] readBuffer = new float[4096];
    private readonly float[] pending = new float[FrameFloats];
    private readonly byte[] frameBytes = new byte[FrameFloats * 2];
    private readonly Limiter limiter = new(Protocol.SampleRate);
    private int pendingCount;
    private volatile float gain = 1f;

    /// <summary>Egy 10 ms-os keret (1920 bájt PCM). A tömb újra lesz használva – másold, ha megtartod.</summary>
    public event Action<byte[]>? FrameReady;

    /// <summary>Keretenként a nyers (erősítés előtti) RMS – a visszhang-érzékelőnek.</summary>
    public Action<float>? RmsTap { get; set; }

    public PeakMeter Meter { get; } = new();

    public float Gain { get => gain; set => gain = Math.Clamp(value, 0f, 8f); }

    public string FormatDescription { get; }

    public LoopbackSource(MMDevice device)
    {
        capture = new WasapiLoopbackCapture(device);
        var format = Normalize(capture.WaveFormat);
        FormatDescription = $"{format.SampleRate} Hz, {format.Channels} csatorna";

        buffer = new BufferedWaveProvider(format)
        {
            ReadFully = false,
            DiscardOnBufferOverflow = true,
            BufferDuration = TimeSpan.FromSeconds(1),
        };

        ISampleProvider s = buffer.ToSampleProvider();
        if (format.Channels == 1)
            s = new MonoToStereoSampleProvider(s);
        else if (format.Channels > 2)
            s = new DownmixToStereo(s);
        if (s.WaveFormat.SampleRate != Protocol.SampleRate)
            s = new WdlResamplingSampleProvider(s, Protocol.SampleRate);
        chain = s;

        capture.DataAvailable += OnDataAvailable;
        capture.RecordingStopped += (_, e) =>
        {
            if (e.Exception != null)
                Log.Write($"A PC hang felvétele leállt: {e.Exception.Message}");
        };
    }

    public void Start() => capture.StartRecording();

    private static WaveFormat Normalize(WaveFormat f)
    {
        if (f is WaveFormatExtensible ext)
        {
            return ext.SubFormat == IeeeFloatSubFormat
                ? WaveFormat.CreateIeeeFloatWaveFormat(f.SampleRate, f.Channels)
                : new WaveFormat(f.SampleRate, f.BitsPerSample, f.Channels);
        }
        return f;
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0) return;
        try
        {
            buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);

            int n;
            while ((n = chain.Read(readBuffer, 0, readBuffer.Length)) > 0)
            {
                for (int i = 0; i < n; i++)
                {
                    pending[pendingCount++] = readBuffer[i];
                    if (pendingCount == FrameFloats)
                        EmitFrame();
                }
            }
        }
        catch (Exception ex)
        {
            // A felvevő szálon egy kezeletlen hiba az egész programot leállítaná.
            pendingCount = 0;
            Log.Write($"Hiba a PC hang feldolgozásában: {ex.Message}");
        }
    }

    private void EmitFrame()
    {
        float g = gain;
        float peak = 0f;
        double sumSquares = 0;

        for (int i = 0; i < FrameFloats; i += 2)
        {
            float l = pending[i];
            float r = pending[i + 1];
            sumSquares += l * l + r * r;

            l *= g;
            r *= g;
            float lg = limiter.GainFor(MathF.Max(MathF.Abs(l), MathF.Abs(r)));
            l *= lg;
            r *= lg;

            float a = MathF.Max(MathF.Abs(l), MathF.Abs(r));
            if (a > peak) peak = a;

            WriteSample(i, l);
            WriteSample(i + 1, r);
        }
        pendingCount = 0;

        Meter.Update(peak);
        RmsTap?.Invoke((float)Math.Sqrt(sumSquares / FrameFloats));
        FrameReady?.Invoke(frameBytes);
    }

    private void WriteSample(int index, float v)
    {
        short s = (short)Math.Clamp(v * 32767f, -32768f, 32767f);
        frameBytes[2 * index] = (byte)s;
        frameBytes[2 * index + 1] = (byte)(s >> 8);
    }

    public void Dispose()
    {
        capture.DataAvailable -= OnDataAvailable;
        try { capture.StopRecording(); } catch { /* már leállt */ }
        capture.Dispose();
    }

    /// <summary>5.1 / 7.1 -> sztereó: bal + jobb, a középső csatornát mindkettőhöz hozzákeveri.</summary>
    private sealed class DownmixToStereo : ISampleProvider
    {
        private readonly ISampleProvider source;
        private readonly int channels;
        private float[] sourceBuffer = Array.Empty<float>();

        public WaveFormat WaveFormat { get; }

        public DownmixToStereo(ISampleProvider source)
        {
            this.source = source;
            channels = source.WaveFormat.Channels;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int frames = count / 2;
            int needed = frames * channels;
            if (sourceBuffer.Length < needed)
                sourceBuffer = new float[needed];

            int got = source.Read(sourceBuffer, 0, needed);
            int gotFrames = got / channels;
            for (int f = 0; f < gotFrames; f++)
            {
                int b = f * channels;
                float l = sourceBuffer[b];
                float r = sourceBuffer[b + 1];
                if (channels >= 3)
                {
                    float c = sourceBuffer[b + 2] * 0.707f;
                    l += c;
                    r += c;
                }
                buffer[offset + 2 * f] = l;
                buffer[offset + 2 * f + 1] = r;
            }
            return gotFrames * 2;
        }
    }
}
