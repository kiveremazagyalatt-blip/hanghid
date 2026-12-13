using System.Buffers.Binary;

namespace HangHid;

/// <summary>
/// Közös protokoll a PC és a telefon között (UDP, egyetlen port).
///
/// Csomag: [0]='H' [1]='B' [2]=típus [3..6]=sorszám (uint32, big endian) [7..]=adat
///
///  0x01 PC_AUDIO      PC -> telefon   48 kHz, sztereó, 16 bit LE PCM, 10 ms (1920 bájt)
///  0x02 MIC_AUDIO     telefon -> PC   48 kHz, mono,    16 bit LE PCM, 10 ms (960 bájt)
///  0x10 HELLO         telefon -> PC   1 bájt flag (bit0: kéri a PC hangot, bit1: küld mikrofont), ~1 mp-enként
///  0x11 BYE           telefon -> PC   kilépés
///  0x12 HELLO_ACK     PC -> telefon   UTF-8 gépnév
///  0x20 DISCOVER      telefon -> broadcast
///  0x21 DISCOVER_ACK  PC -> telefon   UTF-8 gépnév
/// </summary>
internal static class Protocol
{
    public const int Port = 47801;
    public const int HeaderSize = 7;

    public const byte PcAudio = 0x01;
    public const byte MicAudio = 0x02;
    public const byte Hello = 0x10;
    public const byte Bye = 0x11;
    public const byte HelloAck = 0x12;
    public const byte Discover = 0x20;
    public const byte DiscoverAck = 0x21;

    public const byte FlagWantsPcAudio = 0x01;
    public const byte FlagSendsMic = 0x02;

    public const int SampleRate = 48000;
    public const int FrameSamples = 480; // 10 ms

    public static byte[] Build(byte type, uint seq, ReadOnlySpan<byte> payload)
    {
        var packet = new byte[HeaderSize + payload.Length];
        packet[0] = (byte)'H';
        packet[1] = (byte)'B';
        packet[2] = type;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(3, 4), seq);
        payload.CopyTo(packet.AsSpan(HeaderSize));
        return packet;
    }

    public static bool TryParse(byte[] data, out byte type, out uint seq)
    {
        type = 0;
        seq = 0;
        if (data.Length < HeaderSize || data[0] != (byte)'H' || data[1] != (byte)'B')
            return false;
        type = data[2];
        seq = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(3, 4));
        return true;
    }

    /// <summary>Igaz, ha a csomag régebbi vagy ismétlődő (ilyenkor eldobjuk).</summary>
    public static bool IsStale(uint seq, uint last)
    {
        int diff = unchecked((int)(seq - last));
        // Nagy visszaugrás = a másik fél újraindult, azt elfogadjuk.
        return diff <= 0 && diff > -1000;
    }
}
