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
import kotlin.math.abs
import kotlin.math.exp

/**
 * A tényleges hangtovábbítás. Három szál:
 *  - fő szál: ~1 mp-enként HELLO a PC-nek (így tudja a PC, hova küldje a hangot), állapotjelzés
 *  - fogadó szál: PC hang -> erősítés -> AudioTrack (a Bluetooth fülhallgatón szól)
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

    // Limiter a boosthoz (csak a fogadó szál használja)
    private val limiterRelease = exp(-1.0 / (0.12 * Protocol.SAMPLE_RATE)).toFloat()
    private var limiterEnv = 0f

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
        BridgeState.connected = false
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
            BridgeState.connected = connected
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

        // Késleltetés-szabályozás: ennyi képkocka (frame) van még lejátszatlanul az AudioTrackben.
        var writtenFrames = 0L
        var playedFrames = 0L
        var lastHead = 0L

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

                        val bytes = len - Protocol.HEADER
                        val peak = applyGain(buf, Protocol.HEADER, bytes, LiveSettings.playGain)
                        BridgeState.updatePcPeak(peak)

                        // Ha a pufferben már több van a beállítottnál, ezt a keretet eldobjuk,
                        // így a késés nem kúszik fel (pl. Wi-Fi akadás után).
                        val head = track.playbackHeadPosition.toLong() and 0xffffffffL
                        var delta = head - lastHead
                        if (delta < 0) delta += 1L shl 32
                        playedFrames += delta
                        lastHead = head
                        val queued = writtenFrames - playedFrames
                        val target = Protocol.SAMPLE_RATE.toLong() * LiveSettings.playBufferMs / 1000
                        if (queued > target) continue

                        val n = track.write(buf, Protocol.HEADER, bytes, AudioTrack.WRITE_NON_BLOCKING)
                        if (n > 0) writtenFrames += n / 4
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

    /** 16 bites sztereó PCM erősítése helyben, limiterrel. Visszatér a csúccsal (0..1). */
    private fun applyGain(b: ByteArray, offset: Int, bytes: Int, gain: Float): Float {
        var peak = 0f
        var i = offset
        val end = offset + bytes - 3
        while (i <= end) {
            var l = ((b[i].toInt() and 0xff) or (b[i + 1].toInt() shl 8)).toShort() / 32768f * gain
            var r = ((b[i + 2].toInt() and 0xff) or (b[i + 3].toInt() shl 8)).toShort() / 32768f * gain

            val a = maxOf(abs(l), abs(r))
            limiterEnv = if (a > limiterEnv) a else limiterEnv * limiterRelease
            if (limiterEnv > 0.95f) {
                val g = 0.95f / limiterEnv
                l *= g
                r *= g
            }
            val p = maxOf(abs(l), abs(r))
            if (p > peak) peak = p

            if (gain != 1f || limiterEnv > 0.95f) {
                val ls = (l * 32767f).toInt().coerceIn(-32768, 32767)
                val rs = (r * 32767f).toInt().coerceIn(-32768, 32767)
                b[i] = ls.toByte()
                b[i + 1] = (ls shr 8).toByte()
                b[i + 2] = rs.toByte()
                b[i + 3] = (rs shr 8).toByte()
            }
            i += 4
        }
        return peak
    }

    private fun createTrack(): AudioTrack {
        val minBuf = AudioTrack.getMinBufferSize(
            Protocol.SAMPLE_RATE, AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_16BIT,
        )
        // Nagy puffer, de a késést a receiveLoop a beállított értéken tartja.
        val size = maxOf(minBuf * 2, Protocol.SAMPLE_RATE * 4 * 40 / 100)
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
            .build()
    }

    @SuppressLint("MissingPermission") // a BridgeService csak engedély birtokában kapcsolja be a mikrofont
    private fun micLoop(socket: DatagramSocket, host: InetAddress) {
        Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_AUDIO)

        val source = if (noiseSuppression) {
            MediaRecorder.AudioSource.VOICE_COMMUNICATION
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

                if (LiveSettings.micMuted) {
                    packet.fill(0, Protocol.HEADER, packet.size)
                } else {
                    BridgeState.updateMicPeak(peakOf(packet, Protocol.HEADER, Protocol.MIC_FRAME_BYTES))
                }

                Protocol.writeSeq(packet, seq++)
                try { socket.send(datagram) } catch (_: IOException) { if (!running) break }
            }
        } finally {
            try { recorder.stop() } catch (_: Exception) { }
            recorder.release()
        }
    }

    private fun peakOf(b: ByteArray, offset: Int, bytes: Int): Float {
        var peak = 0
        var i = offset
        while (i < offset + bytes - 1) {
            val s = abs(((b[i].toInt() and 0xff) or (b[i + 1].toInt() shl 8)).toShort().toInt())
            if (s > peak) peak = s
            i += 2
        }
        return peak / 32768f
    }

    private fun sleepWhileRunning(ms: Long) {
        val end = SystemClock.elapsedRealtime() + ms
        while (running && SystemClock.elapsedRealtime() < end) {
            try { Thread.sleep(50) } catch (_: InterruptedException) { return }
        }
    }
}
