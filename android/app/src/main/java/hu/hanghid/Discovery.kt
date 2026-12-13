package hu.hanghid

import android.os.SystemClock
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.NetworkInterface
import java.net.SocketTimeoutException

/** A PC megkeresése a helyi hálózaton UDP broadcasttal. */
object Discovery {

    /** Visszaadja: (IP cím, gépnév), vagy null ha nem talált semmit. Ne a fő szálon hívd! */
    fun find(timeoutMs: Long = 2000): Pair<String, String>? {
        val request = Protocol.build(Protocol.DISCOVER, 0)
        val targets = broadcastAddresses() + InetAddress.getByName("255.255.255.255")

        DatagramSocket().use { socket ->
            socket.broadcast = true
            socket.soTimeout = 250
            val buf = ByteArray(512)
            val packet = DatagramPacket(buf, buf.size)
            val deadline = SystemClock.elapsedRealtime() + timeoutMs
            var nextSend = 0L

            while (SystemClock.elapsedRealtime() < deadline) {
                val now = SystemClock.elapsedRealtime()
                if (now >= nextSend) {
                    for (target in targets) {
                        try {
                            socket.send(DatagramPacket(request, request.size, target, Protocol.PORT))
                        } catch (_: IOException) { }
                    }
                    nextSend = now + 500
                }

                packet.length = buf.size
                try {
                    socket.receive(packet)
                } catch (_: SocketTimeoutException) {
                    continue
                }

                if (Protocol.isValid(buf, packet.length) && buf[2] == Protocol.DISCOVER_ACK) {
                    val name = String(buf, Protocol.HEADER, packet.length - Protocol.HEADER, Charsets.UTF_8)
                    val ip = packet.address.hostAddress ?: continue
                    return ip to name
                }
            }
        }
        return null
    }

    private fun broadcastAddresses(): List<InetAddress> = try {
        NetworkInterface.getNetworkInterfaces().toList()
            .filter { it.isUp && !it.isLoopback }
            .flatMap { ni -> ni.interfaceAddresses.mapNotNull { it.broadcast } }
            .distinct()
    } catch (_: Exception) {
        emptyList()
    }
}
