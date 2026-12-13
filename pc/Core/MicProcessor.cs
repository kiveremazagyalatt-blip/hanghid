namespace HangHid;

/// <summary>
/// A telefonról jövő mikrofonhang feldolgozása, helyben (in-place):
/// AI zajszűrés (RNNoise) -> erősítés (boost) -> limiter -> némítás -> szintmérés.
/// </summary>
internal sealed class MicProcessor : IDisposable
{
    private const int N = Protocol.FrameSamples;

    private readonly float[] input = new float[N];
    private readonly float[] denoised = new float[N];
    private readonly Limiter limiter = new(Protocol.SampleRate);
    private readonly object rnnGate = new();
    private IntPtr rnn;

    private volatile bool noiseSuppression = true;
    private volatile float noiseStrength = 1f;
    private volatile float gain = 1f;
    private volatile bool muted;
    private volatile bool voiceGate;
    private float gateGain = 1f;
    private int gateHold;

    public bool NoiseSuppression { get => noiseSuppression; set => noiseSuppression = value; }

    /// <summary>0..1 – mennyire keverje a szűrt jelet az eredetihez.</summary>
    public float NoiseStrength { get => noiseStrength; set => noiseStrength = Math.Clamp(value, 0f, 1f); }

    /// <summary>Lineáris szorzó, 1 = 100%.</summary>
    public float Gain { get => gain; set => gain = Math.Clamp(value, 0f, 8f); }

    public bool Muted { get => muted; set => muted = value; }

    /// <summary>Csendkapu: ha az RNNoise szerint épp nem beszélsz, teljesen elhalkít.</summary>
    public bool VoiceGate { get => voiceGate; set => voiceGate = value; }

    /// <summary>Az utolsó keret beszéd-valószínűsége (0..1), ha fut a zajszűrés.</summary>
    public float LastVoiceProbability { get; private set; }

    /// <summary>null = még nem próbálta, true = betöltve, false = nem elérhető a rnnoise.dll.</summary>
    public bool? NoiseSuppressionAvailable { get; private set; }

    public string? NoiseSuppressionError { get; private set; }

    public PeakMeter Meter { get; } = new();

    /// <summary>A feldolgozatlan bemenet RMS-e (0..1) – a visszhang-érzékelőnek.</summary>
    public float LastInputRms { get; private set; }

    public void Process(byte[] buffer, int offset, int count)
    {
        int samples = count / 2;
        if (samples <= 0) return;
        int n = Math.Min(samples, N);

        double sumSquares = 0;
        for (int i = 0; i < n; i++)
        {
            float s = (short)(buffer[offset + 2 * i] | (buffer[offset + 2 * i + 1] << 8));
            input[i] = s;
            sumSquares += (double)s * s;
        }
        LastInputRms = (float)Math.Sqrt(sumSquares / n) / 32768f;

        if (noiseSuppression && n == N && EnsureRnNoise())
        {
            float vad = 1f;
            lock (rnnGate)
            {
                if (rnn != IntPtr.Zero)
                    vad = RnNoise.rnnoise_process_frame(rnn, denoised, input);
            }
            LastVoiceProbability = vad;

            float wet = noiseStrength;
            float dry = 1f - wet;

            // Csendkapu: beszédnél azonnal kinyit, utána 200 ms-ig nyitva tart, majd lágyan zár.
            float target = 1f;
            if (voiceGate)
            {
                if (vad > 0.5f) gateHold = 20;
                else if (gateHold > 0) gateHold--;
                target = gateHold > 0 ? 1f : 0.03f;
            }
            float startGain = gateGain;
            gateGain = target > gateGain ? target : gateGain * 0.8f + target * 0.2f;

            for (int i = 0; i < N; i++)
            {
                float gg = startGain + (gateGain - startGain) * i / N; // keret közben átúsztatva, hogy ne kattogjon
                input[i] = (wet * denoised[i] + dry * input[i]) * gg;
            }
        }
        else
        {
            gateGain = 1f;
        }

        float g = muted ? 0f : gain;
        float peak = 0f;
        for (int i = 0; i < n; i++)
        {
            float x = input[i] / 32768f * g;
            x *= limiter.GainFor(MathF.Abs(x));
            float a = MathF.Abs(x);
            if (a > peak) peak = a;
            short s = (short)Math.Clamp(x * 32767f, -32768f, 32767f);
            buffer[offset + 2 * i] = (byte)s;
            buffer[offset + 2 * i + 1] = (byte)(s >> 8);
        }
        Meter.Update(peak);
    }

    private bool EnsureRnNoise()
    {
        if (NoiseSuppressionAvailable == true) return true;
        if (NoiseSuppressionAvailable == false) return false;

        try
        {
            var state = RnNoise.rnnoise_create(IntPtr.Zero);
            lock (rnnGate) rnn = state;
            NoiseSuppressionAvailable = state != IntPtr.Zero;
            if (state == IntPtr.Zero) NoiseSuppressionError = "Az RNNoise nem indult el.";
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            NoiseSuppressionAvailable = false;
            NoiseSuppressionError = "Hiányzik a rnnoise.dll – az AI zajszűrés nem elérhető.";
            Log.Write($"RNNoise hiba: {ex.Message}");
        }
        return NoiseSuppressionAvailable == true;
    }

    public void Dispose()
    {
        lock (rnnGate)
        {
            if (rnn != IntPtr.Zero)
            {
                RnNoise.rnnoise_destroy(rnn);
                rnn = IntPtr.Zero;
            }
        }
    }
}
