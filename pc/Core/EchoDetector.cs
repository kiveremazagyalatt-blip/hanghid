using System.Diagnostics;

namespace HangHid;

/// <summary>
/// Visszhang-érzékelő: ha a telefonra küldött PC hang hangerő-görbéje (kis késéssel)
/// együtt mozog a mikrofonéval, akkor a mikrofonod valahogy visszakerül a PC hangjába
/// – vagyis visszahallod magad a fülhallgatóban.
///
/// 10 ms-os időrésekben tárolja mindkét irány RMS-ét, és másodpercenként
/// korrelációt számol 0–600 ms közötti késésekre.
/// </summary>
internal sealed class EchoDetector
{
    private const int Slots = 400;   // 4 mp
    private const int Window = 300;  // 3 mp-t vizsgál
    private const int MaxLag = 60;   // 600 ms

    private readonly float[] mic = new float[Slots];
    private readonly float[] pc = new float[Slots];
    private readonly long[] micStamp = new long[Slots];
    private readonly long[] pcStamp = new long[Slots];
    private readonly Stopwatch clock = Stopwatch.StartNew();

    private int hits;
    private long lastDetectedMs = -100_000;

    public void AddMic(float rms) => Add(mic, micStamp, rms);

    public void AddPc(float rms) => Add(pc, pcStamp, rms);

    private void Add(float[] values, long[] stamps, float rms)
    {
        long slot = clock.ElapsedMilliseconds / 10;
        int i = (int)(slot % Slots);
        lock (values)
        {
            if (stamps[i] != slot)
            {
                stamps[i] = slot;
                values[i] = rms;
            }
            else if (rms > values[i])
            {
                values[i] = rms;
            }
        }
    }

    /// <summary>Másodpercenként hívd. Igaz, ha az utóbbi 5 mp-ben visszhangot érzékelt.</summary>
    public bool Analyze()
    {
        long now = clock.ElapsedMilliseconds / 10 - 1; // az utolsó lezárt rés
        var m = Snapshot(mic, micStamp, now);
        var p = Snapshot(pc, pcStamp, now);

        // m[k] és p[k]: k = 0 a legrégebbi, Window+MaxLag-1 a legfrissebb
        bool detected = false;
        if (Active(m) && Active(p))
        {
            float best = 0f;
            for (int lag = 0; lag <= MaxLag; lag++)
            {
                // a mikrofon a [0, Window) tartományban, a PC hang lag réssel később
                float c = Correlation(m, 0, p, lag, Window);
                if (c > best) best = c;
            }
            detected = best > 0.8f;
        }

        hits = detected ? hits + 1 : 0;
        if (hits >= 2)
            lastDetectedMs = clock.ElapsedMilliseconds;
        return clock.ElapsedMilliseconds - lastDetectedMs < 5000;
    }

    private static float[] Snapshot(float[] values, long[] stamps, long newestSlot)
    {
        int len = Window + MaxLag;
        var result = new float[len];
        lock (values)
        {
            for (int k = 0; k < len; k++)
            {
                long slot = newestSlot - (len - 1 - k);
                if (slot < 0) continue;
                int i = (int)(slot % Slots);
                result[k] = stamps[i] == slot ? values[i] : 0f;
            }
        }
        return result;
    }

    /// <summary>Van-e benne érdemi, változó jel (beszéd), nem csak csend vagy állandó zúgás.</summary>
    private static bool Active(float[] x)
    {
        float max = 0f;
        double sum = 0;
        foreach (var v in x)
        {
            if (v > max) max = v;
            sum += v;
        }
        double mean = sum / x.Length;
        return max > 0.02f && max > mean * 2.5;
    }

    private static float Correlation(float[] a, int aStart, float[] b, int bStart, int n)
    {
        double ma = 0, mb = 0;
        for (int i = 0; i < n; i++)
        {
            ma += a[aStart + i];
            mb += b[bStart + i];
        }
        ma /= n;
        mb /= n;

        double cov = 0, va = 0, vb = 0;
        for (int i = 0; i < n; i++)
        {
            double da = a[aStart + i] - ma;
            double db = b[bStart + i] - mb;
            cov += da * db;
            va += da * da;
            vb += db * db;
        }
        if (va < 1e-9 || vb < 1e-9) return 0f;
        return (float)(cov / Math.Sqrt(va * vb));
    }
}
