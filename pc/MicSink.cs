using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace HangHid;

/// <summary>
/// A telefonról érkező mikrofonhangot lejátssza egy kimeneti eszközre –
/// ez a VB-Audio "CABLE Input". A "CABLE Output" így mikrofonként jelenik meg
/// a Windowsban (Discord, OBS, játékok stb.).
/// </summary>
internal sealed class MicSink : IDisposable
{
    private static readonly TimeSpan MaxLatency = TimeSpan.FromMilliseconds(150);

    private readonly BufferedWaveProvider buffer;
    private readonly WasapiOut output;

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

        output = new WasapiOut(device, AudioClientShareMode.Shared, true, 40);
        output.Init(s);
        output.Play();
    }

    public void Push(byte[] data, int offset, int count)
    {
        // Ha a puffer túl nagyra nő (pl. Wi-Fi akadás után egyszerre jött sok csomag),
        // eldobjuk, hogy ne csússzon el a késleltetés.
        if (buffer.BufferedDuration > MaxLatency)
            buffer.ClearBuffer();
        buffer.AddSamples(data, offset, count);
    }

    public void Dispose()
    {
        try { output.Stop(); } catch { /* mindegy */ }
        output.Dispose();
    }
}
