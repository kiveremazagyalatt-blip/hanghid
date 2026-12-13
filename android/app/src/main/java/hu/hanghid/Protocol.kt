package hu.hanghid

/**
 * Közös protokoll a PC programmal (UDP, egyetlen port). Részletek: pc/Protocol.cs
 *
 * Csomag: [0]='H' [1]='B' [2]=típus [3..6]=sorszám (big endian) [7..]=adat
 */
object Protocol {
    const val PORT = 47801
    const val HEADER = 7

    const val PC_AUDIO: Byte = 0x01
    const val MIC_AUDIO: Byte = 0x02
    const val HELLO: Byte = 0x10
    const val BYE: Byte = 0x11
    const val HELLO_ACK: Byte = 0x12
    const val DISCOVER: Byte = 0x20
    const val DISCOVER_ACK: Byte = 0x21

    const val FLAG_WANTS_PC_AUDIO = 0x01
    const val FLAG_SENDS_MIC = 0x02

    const val SAMPLE_RATE = 48000
    const val FRAME_SAMPLES = 480 // 10 ms
    const val PC_FRAME_BYTES = FRAME_SAMPLES * 2 * 2 // sztereó, 16 bit
    const val MIC_FRAME_BYTES = FRAME_SAMPLES * 2 // mono, 16 bit

    private const val M0: Byte = 0x48 // 'H'
    private const val M1: Byte = 0x42 // 'B'

    fun isValid(b: ByteArray, len: Int): Boolean = len >= HEADER && b[0] == M0 && b[1] == M1

    fun writeHeader(b: ByteArray, type: Byte, seq: Int) {
        b[0] = M0
        b[1] = M1
        b[2] = type
        writeSeq(b, seq)
    }

    fun writeSeq(b: ByteArray, seq: Int) {
        b[3] = (seq ushr 24).toByte()
        b[4] = (seq ushr 16).toByte()
        b[5] = (seq ushr 8).toByte()
        b[6] = seq.toByte()
    }

    fun readSeq(b: ByteArray): Int =
        ((b[3].toInt() and 0xff) shl 24) or
            ((b[4].toInt() and 0xff) shl 16) or
            ((b[5].toInt() and 0xff) shl 8) or
            (b[6].toInt() and 0xff)

    fun build(type: Byte, seq: Int, payload: ByteArray = ByteArray(0)): ByteArray {
        val b = ByteArray(HEADER + payload.size)
        writeHeader(b, type, seq)
        payload.copyInto(b, HEADER)
        return b
    }

    /** Igaz, ha a csomag régebbi/ismétlődő. Nagy visszaugrás = a PC újraindult, azt elfogadjuk. */
    fun isStale(seq: Int, last: Int): Boolean {
        val diff = seq - last
        return diff <= 0 && diff > -1000
    }
}
