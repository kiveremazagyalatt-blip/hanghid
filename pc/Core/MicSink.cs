using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace HangHid;

/// <summary>
/// A (már feldolgozott) mikrofonhangot lejátssza egy kimeneti eszközre – ez a VB-Audio
/// "CABLE Input". A "CABLE Output" így mikrofonként jelenik meg a Windowsban.
/// </summary>
internal sealed class MicSink : IDisposable
{
    private readonly BufferedWaveProvider buffer;
    private readonly WasapiOut output;
    private byte[] discard = new byte[9600];
    private volatile int targetLatencyMs = 80;

    /// <summary>Ennyi ms hangot tart legfeljebb pufferben; a többit eldobja, hogy ne nőjön a késés.</summary>
    public int TargetLatencyMs { get => targetLatencyMs; set => targetLatencyMs = Math.Clamp(value, 20, 500); }

    public MicSink(MMDevice device)
    {
        buffer = new BufferedWaveProvider(new WaveFormat(Protocol.SampleRate, 16, 1))
        {
            ReadFully = true, // ha nincs adat, csendet ad
            DiscardOnBufferOverflow = true,
            BufferDuration = TimeSpan.FromSeconds(2),
        };

        var mix = device.AudioClient.MixFormat;
        ISampleProvider s = buffer.ToSampleProvider();
        if (mix.Channels >= 2)
            s = new MonoToStereoSampleProvider(s);
        if (mix.SampleRate != Protocol.SampleRate)
            s = new WdlResamplingSampleProvider(s, mix.SampleRate);

        output = new WasapiOut(device, AudioClientShareMode.Shared, true, 30);
        output.Init(s);
        output.Play();
    }

    public void Push(byte[] data, int offset, int count)
    {
        buffer.AddSamples(data, offset, count);

        // Ha Wi-Fi akadás után egyszerre sok csomag jön, a fölösleget eldobjuk,
        // így a késleltetés visszaáll a beállított értékre.
        int bufferedMs = (int)buffer.BufferedDuration.TotalMilliseconds;
        int target = targetLatencyMs;
        if (bufferedMs > target + 40)
        {
            int excessBytes = (bufferedMs - target) * Protocol.SampleRate / 1000 * 2;
            if (discard.Length < excessBytes) discard = new byte[excessBytes];
            buffer.Read(discard, 0, excessBytes);
        }
    }

    public void Dispose()
    {
        try { output.Stop(); } catch { /* mindegy */ }
        output.Dispose();
    }
}
