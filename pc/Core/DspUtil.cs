namespace HangHid;

/// <summary>
/// Egyszerű csúcs-limiter: azonnali felfutás, lassú lecsengés.
/// Boost mellett ez akadályozza meg a torzító túlvezérlést (clipping).
/// </summary>
internal sealed class Limiter
{
    private const float Threshold = 0.95f;
    private readonly float release;
    private float envelope;

    public Limiter(int sampleRate, float releaseSeconds = 0.12f)
    {
        release = MathF.Exp(-1f / (releaseSeconds * sampleRate));
    }

    /// <summary>A szükséges szorzó az adott (abszolút) csúcsértékhez. Mintánként egyszer hívd.</summary>
    public float GainFor(float absPeak)
    {
        envelope = absPeak > envelope ? absPeak : envelope * release;
        return envelope > Threshold ? Threshold / envelope : 1f;
    }
}

/// <summary>
/// Szálbiztos csúcsérték-gyűjtő a hangszintmérőkhöz: a hangszál beírja a maximumot,
/// a UI kiolvassa és lenullázza.
/// </summary>
internal sealed class PeakMeter
{
    private int bits;

    public void Update(float peak)
    {
        while (true)
        {
            int current = Volatile.Read(ref bits);
            if (BitConverter.Int32BitsToSingle(current) >= peak) return;
            if (Interlocked.CompareExchange(ref bits, BitConverter.SingleToInt32Bits(peak), current) == current) return;
        }
    }

    public float Take() => BitConverter.Int32BitsToSingle(Interlocked.Exchange(ref bits, 0));
}
