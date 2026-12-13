using System.Net;
using System.Net.Sockets;
using System.Text;

namespace HangHid;

internal readonly record struct BridgeStats(bool Connected, string? PhoneAddress, bool PhoneWantsAudio, bool PhoneSendsMic, int TxPerSecond, int RxPerSecond);

/// <summary>
/// UDP szerver: fogadja a telefon jelentkezését és mikrofonhangját,
/// és a PC hangját a telefon címére küldi.
/// </summary>
internal sealed class BridgeServer : IDisposable
{
    private static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(4);

    private readonly UdpClient udp;
    private readonly byte[] machineName = Encoding.UTF8.GetBytes(Environment.MachineName);
    private readonly object gate = new();

    private IPEndPoint? client;
    private byte clientFlags;
    private DateTime lastHello;
    private uint txSeq;
    private uint lastMicSeq;
    private bool haveMicSeq;

    private int txPackets;
    private int rxPackets;

    /// <summary>Beérkezett mikrofonkeret (buffer, offset, count) – a fogadó szálon hívódik.</summary>
    public Action<byte[], int, int>? MicFrameReceived { get; set; }

    public BridgeServer()
    {
        udp = new UdpClient(Protocol.Port);
        udp.Client.SendBufferSize = 256 * 1024;
        udp.Client.ReceiveBufferSize = 256 * 1024;

        if (OperatingSystem.IsWindows())
        {
            // Windows alatt egy "port unreachable" ICMP után a következő Receive kivételt dob.
            const int SIO_UDP_CONNRESET = -1744830452;
            udp.Client.IOControl(SIO_UDP_CONNRESET, new byte[] { 0, 0, 0, 0 }, null);
        }
    }

    /// <summary>A PC hang egy 10 ms-os keretének elküldése a telefonra (a felvevő szálról hívódik).</summary>
    public void SendPcFrame(byte[] pcm)
    {
        IPEndPoint? target;
        lock (gate)
        {
            target = client;
            if (target == null || (clientFlags & Protocol.FlagWantsPcAudio) == 0)
                return;
        }

        var packet = Protocol.Build(Protocol.PcAudio, txSeq++, pcm);
        try
        {
            udp.Send(packet, packet.Length, target);
            Interlocked.Increment(ref txPackets);
        }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try
            {
                r = await udp.ReceiveAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }

            if (!Protocol.TryParse(r.Buffer, out byte type, out uint seq))
                continue;

            try
            {
                switch (type)
                {
                    case Protocol.Discover:
                        Reply(Protocol.DiscoverAck, r.RemoteEndPoint);
                        break;

                    case Protocol.Hello:
                        HandleHello(r.RemoteEndPoint, r.Buffer.Length > Protocol.HeaderSize ? r.Buffer[Protocol.HeaderSize] : (byte)0);
                        Reply(Protocol.HelloAck, r.RemoteEndPoint);
                        break;

                    case Protocol.Bye:
                        lock (gate)
                        {
                            if (client != null && client.Equals(r.RemoteEndPoint))
                            {
                                Log.Write($"A telefon lecsatlakozott ({client.Address}).");
                                client = null;
                            }
                        }
                        break;

                    case Protocol.MicAudio:
                        HandleMic(r, seq);
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Write($"Hiba egy csomag feldolgozásakor: {ex.Message}");
            }
        }
    }

    private void HandleHello(IPEndPoint from, byte flags)
    {
        lock (gate)
        {
            if (client == null || !client.Equals(from) || clientFlags != flags)
            {
                bool isNew = client == null || !client.Equals(from);
                client = from;
                clientFlags = flags;
                if (isNew) haveMicSeq = false;

                var parts = new List<string>();
                if ((flags & Protocol.FlagWantsPcAudio) != 0) parts.Add("PC hang → telefon");
                if ((flags & Protocol.FlagSendsMic) != 0) parts.Add("mikrofon → PC");
                Log.Write($"{(isNew ? "Telefon csatlakozott" : "Beállítás változott")}: {from.Address} [{string.Join(", ", parts)}]");
            }
            lastHello = DateTime.UtcNow;
        }
    }

    private void HandleMic(UdpReceiveResult r, uint seq)
    {
        lock (gate)
        {
            if (client == null || !client.Equals(r.RemoteEndPoint))
                return;
            if (haveMicSeq && Protocol.IsStale(seq, lastMicSeq))
                return;
            lastMicSeq = seq;
            haveMicSeq = true;
        }
        Interlocked.Increment(ref rxPackets);
        MicFrameReceived?.Invoke(r.Buffer, Protocol.HeaderSize, r.Buffer.Length - Protocol.HeaderSize);
    }

    private void Reply(byte type, IPEndPoint to)
    {
        var packet = Protocol.Build(type, 0, machineName);
        try { udp.Send(packet, packet.Length, to); } catch (SocketException) { }
    }

    /// <summary>Másodpercenként hívandó: időtúllépés kezelése és statisztika.</summary>
    public BridgeStats Tick()
    {
        int tx = Interlocked.Exchange(ref txPackets, 0);
        int rx = Interlocked.Exchange(ref rxPackets, 0);
        lock (gate)
        {
            if (client != null && DateTime.UtcNow - lastHello > ClientTimeout)
            {
                Log.Write($"A telefon nem válaszol, kapcsolat bontva ({client.Address}).");
                client = null;
            }
            return new BridgeStats(
                client != null,
                client?.Address.ToString(),
                (clientFlags & Protocol.FlagWantsPcAudio) != 0,
                (clientFlags & Protocol.FlagSendsMic) != 0,
                tx, rx);
        }
    }

    public void Dispose() => udp.Dispose();
}
