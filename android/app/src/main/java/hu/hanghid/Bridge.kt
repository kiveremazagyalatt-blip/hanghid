package hu.hanghid

import android.annotation.SuppressLint
import android.content.Context
import android.media.AudioAttributes
import android.media.AudioDeviceInfo
import android.media.AudioFormat
import android.media.AudioManager
import android.media.AudioRecord
import android.media.AudioTrack
import android.media.MediaRecorder
import android.os.Process
import android.os.SystemClock
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.SocketTimeoutException
import kotlin.concurrent.thread

/**
 * A tényleges hangtovábbítás. Három szál:
 *  - fő szál: ~1 mp-enként HELLO a PC-nek (így tudja a PC, hova küldje a hangot), állapotjelzés
 *  - fogadó szál: PC hang -> AudioTrack (Android a csatlakoztatott Bluetooth fülhallgatón játssza le)
 *  - mikrofon szál: a telefon BEÉPÍTETT mikrofonja -> PC
 */
class Bridge(
    private val context: Context,
    private val hostName: String,
    private val play: Boolean,
    private val mic: Boolean,
    private val noiseSuppression: Boolean,
    private val onStatus: (String) -> Unit,
) {
    @Volatile private var running = false
    @Volatile private var lastAckMs = 0L
    @Volatile private var pcName = ""
    @Volatile private var error: String? = null
    private var mainThread: Thread? = null

    fun start() {
        running = true
        mainThread = thread(name = "hanghid-main") { runMain() }
    }

    fun stop() {
        running = false
        mainThread?.interrupt()
    }

    private fun runMain() {
        onStatus("Kapcsolódás: $hostName…")
        val host = try {
            InetAddress.getByName(hostName)
        } catch (e: Exception) {
            onStatus("Hibás cím: $hostName")
            return
        }

        val socket = try {
            DatagramSocket().apply {
                soTimeout = 500
                receiveBufferSize = 256 * 1024
            }
        } catch (e: IOException) {
            onStatus("Hálózati hiba: ${e.message}")
            return
        }

        val workers = mutableListOf<Thread>()
        workers += thread(name = "hanghid-rx") { receiveLoop(socket) }
        if (mic) workers += thread(name = "hanghid-mic") { micLoop(socket, host) }

        helloLoop(socket, host)

        for (w in workers) {
            try { w.join(1500) } catch (_: InterruptedException) { }
        }
        socket.close()
    }

    private fun helloLoop(socket: DatagramSocket, host: InetAddress) {
        val flags = (if (play) Protocol.FLAG_WANTS_PC_AUDIO else 0) or
            (if (mic) Protocol.FLAG_SENDS_MIC else 0)
        val hello = Protocol.build(Protocol.HELLO, 0, byteArrayOf(flags.toByte()))
        val helloPacket = DatagramPacket(hello, hello.size, host, Protocol.PORT)
        var shown = ""

        while (running) {
            try { socket.send(helloPacket) } catch (_: IOException) { }
            sleepWhileRunning(1000)
            if (!running) break

            val connected = SystemClock.elapsedRealtime() - lastAckMs < 3000
            var text = if (connected) {
                "Kapcsolódva: $pcName (${host.hostAddress})"
            } else {
                "Nincs válasz a PC-től (${host.hostAddress}).\nFut a HangHíd a gépen? Ugyanazon a hálózaton vagytok? Tűzfal?"
            }
            error?.let { text += "\n$it" }
            if (text != shown) {
                onStatus(text)
                shown = text
            }
        }

        try {
            val bye = Protocol.build(Protocol.BYE, 0)
            socket.send(DatagramPacket(bye, bye.size, host, Protocol.PORT))
        } catch (_: Exception) { }
    }

    private fun receiveLoop(socket: DatagramSocket) {
        Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_AUDIO)
        val track = if (play) createTrack() else null
        track?.play()

        val buf = ByteArray(4096)
        val packet = DatagramPacket(buf, buf.size)
        var lastSeq = 0
        var haveSeq = false

        try {
            while (running) {
                packet.length = buf.size // a receive() felülírja a hosszt, minden körben vissza kell állítani
                try {
                    socket.receive(packet)
                } catch (_: SocketTimeoutException) {
                    continue
                } catch (_: IOException) {
                    break
                }

                val len = packet.length
                if (!Protocol.isValid(buf, len)) continue

                when (buf[2]) {
                    Protocol.PC_AUDIO -> {
                        if (track == null) continue
                        val seq = Protocol.readSeq(buf)
                        if (haveSeq && Protocol.isStale(seq, lastSeq)) continue
                        lastSeq = seq
                        haveSeq = true
                        // Nem blokkoló írás: ha a puffer tele van, a keret elveszik,
                        // így a késleltetés nem tud a puffer méreténél nagyobbra nőni.
                        track.write(buf, Protocol.HEADER, len - Protocol.HEADER, AudioTrack.WRITE_NON_BLOCKING)
                    }
                    Protocol.HELLO_ACK -> {
                        pcName = String(buf, Protocol.HEADER, len - Protocol.HEADER, Charsets.UTF_8)
                        lastAckMs = SystemClock.elapsedRealtime()
                    }
                }
            }
        } finally {
            track?.let {
                try { it.stop() } catch (_: Exception) { }
                it.release()
            }
        }
    }

    private fun createTrack(): AudioTrack {
        val minBuf = AudioTrack.getMinBufferSize(
            Protocol.SAMPLE_RATE, AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_16BIT,
        )
        // kb. 80–100 ms puffer: elég a Wi-Fi ingadozására, de nem túl nagy késleltetés
        val size = maxOf(minBuf * 2, Protocol.PC_FRAME_BYTES * 8)
        return AudioTrack.Builder()
            .setAudioAttributes(
                AudioAttributes.Builder()
                    .setUsage(AudioAttributes.USAGE_MEDIA)
                    .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC)
                    .build(),
            )
            .setAudioFormat(
                AudioFormat.Builder()
                    .setSampleRate(Protocol.SAMPLE_RATE)
                    .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                    .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO)
                    .build(),
            )
            .setBufferSizeInBytes(size)
            .setTransferMode(AudioTrack.MODE_STREAM)
            .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
            .build()
    }

    @SuppressLint("MissingPermission") // a BridgeService csak engedély birtokában kapcsolja be a mikrofont
    private fun micLoop(socket: DatagramSocket, host: InetAddress) {
        Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_AUDIO)

        val source = if (noiseSuppression) {
            MediaRecorder.AudioSource.VOICE_COMMUNICATION // zajszűrés + visszhangszűrés
        } else {
            MediaRecorder.AudioSource.MIC
        }
        val minBuf = AudioRecord.getMinBufferSize(
            Protocol.SAMPLE_RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT,
        )
        if (minBuf <= 0) {
            error = "A telefon nem támogatja a 48 kHz-es mikrofont."
            return
        }

        val recorder = try {
            AudioRecord(
                source, Protocol.SAMPLE_RATE, AudioFormat.CHANNEL_IN_MONO,
                AudioFormat.ENCODING_PCM_16BIT, maxOf(minBuf, Protocol.MIC_FRAME_BYTES * 4),
            )
        } catch (e: Exception) {
            error = "Mikrofon hiba: ${e.message}"
            return
        }
        if (recorder.state != AudioRecord.STATE_INITIALIZED) {
            recorder.release()
            error = "Nem sikerült megnyitni a mikrofont (használja másik app?)."
            return
        }

        // Mindig a telefon saját mikrofonját kérjük. Ha a Bluetooth fülhallgató mikrofonja
        // menne, a fülhallgató "telefon módba" (HFP) váltana, és a zene minősége nagyon leromlana.
        val audioManager = context.getSystemService(AudioManager::class.java)
        audioManager.getDevices(AudioManager.GET_DEVICES_INPUTS)
            .firstOrNull { it.type == AudioDeviceInfo.TYPE_BUILTIN_MIC }
            ?.let { recorder.setPreferredDevice(it) }

        val packet = ByteArray(Protocol.HEADER + Protocol.MIC_FRAME_BYTES)
        Protocol.writeHeader(packet, Protocol.MIC_AUDIO, 0)
        val datagram = DatagramPacket(packet, packet.size, host, Protocol.PORT)
        var seq = 0

        try {
            recorder.startRecording()
            while (running) {
                var off = 0
                while (off < Protocol.MIC_FRAME_BYTES && running) {
                    val n = recorder.read(packet, Protocol.HEADER + off, Protocol.MIC_FRAME_BYTES - off)
                    if (n < 0) {
                        error = "Mikrofon olvasási hiba ($n)."
                        return
                    }
                    off += n
                }
                if (!running) break
                Protocol.writeSeq(packet, seq++)
                try { socket.send(datagram) } catch (_: IOException) { if (!running) break }
            }
        } finally {
            try { recorder.stop() } catch (_: Exception) { }
            recorder.release()
        }
    }

    private fun sleepWhileRunning(ms: Long) {
        val end = SystemClock.elapsedRealtime() + ms
        while (running && SystemClock.elapsedRealtime() < end) {
            try { Thread.sleep(50) } catch (_: InterruptedException) { return }
        }
    }
}
