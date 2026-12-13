package hu.hanghid

import java.util.concurrent.atomic.AtomicInteger

/** Futás közben is állítható beállítások (a UI írja, a hangszálak olvassák). */
object LiveSettings {
    /** A fülhallgató felé ennyi ms hangot tart legfeljebb pufferben. */
    @Volatile var playBufferMs = 80

    /** A PC hang erősítése a telefonon (1 = 100%). */
    @Volatile var playGain = 1f

    @Volatile var micMuted = false
}

/** Élő állapot a UI-nak. */
object BridgeState {
    @Volatile var connected = false

    private val pcPeak = AtomicInteger(0)
    private val micPeak = AtomicInteger(0)

    fun updatePcPeak(v: Float) = update(pcPeak, v)
    fun updateMicPeak(v: Float) = update(micPeak, v)

    /** Az utolsó kiolvasás óta mért csúcsérték (0..1), majd lenullázza. */
    fun takePcPeak(): Float = Float.fromBits(pcPeak.getAndSet(0))
    fun takeMicPeak(): Float = Float.fromBits(micPeak.getAndSet(0))

    private fun update(a: AtomicInteger, v: Float) {
        while (true) {
            val current = a.get()
            if (Float.fromBits(current) >= v) return
            if (a.compareAndSet(current, v.toRawBits())) return
        }
    }
}
