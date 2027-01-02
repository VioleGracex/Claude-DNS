package com.aidns.android.net

import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress
import java.net.SocketTimeoutException

/** Plain DNS exchange over UDP. Packets from another address or with another id or question are ignored. */
object PlainDns {
    private const val RESEND_AFTER_MS = 900

    /** One lost packet is normal on mobile networks, so the question is repeated until the time is over. */
    fun exchange(socket: DatagramSocket, server: InetSocketAddress, query: ByteArray, timeoutMs: Int): ByteArray? {
        socket.connect(server)
        val deadline = System.nanoTime() + timeoutMs * 1_000_000L
        val buf = ByteArray(4096)
        while (true) {
            val left = ((deadline - System.nanoTime()) / 1_000_000L).toInt()
            if (left <= 0) return null
            socket.send(DatagramPacket(query, query.size))
            val resendAt = System.nanoTime() + minOf(left, RESEND_AFTER_MS) * 1_000_000L
            while (true) {
                val wait = ((resendAt - System.nanoTime()) / 1_000_000L).toInt()
                if (wait <= 0) break
                socket.soTimeout = wait
                val pkt = DatagramPacket(buf, buf.size)
                try {
                    socket.receive(pkt)
                } catch (_: SocketTimeoutException) {
                    break
                }
                val reply = buf.copyOf(pkt.length)
                if (answers(query, reply)) return reply
            }
        }
    }

    fun answers(query: ByteArray, reply: ByteArray): Boolean {
        if (query.size < 12 || reply.size < 12) return false
        if (reply[0] != query[0] || reply[1] != query[1] || reply[2].toInt() and 0x80 == 0) return false
        val asked = DnsWireCodec.parseQuestion(query) ?: return false
        val got = DnsWireCodec.parseQuestion(reply) ?: return false
        return asked.qtype == got.qtype && asked.qname.equals(got.qname, ignoreCase = true)
    }

    /** "No such name" (3) is a valid answer; refusals and server failures are not. */
    fun toReply(bytes: ByteArray, elapsedMs: Long): DohReply {
        val rcode = bytes[3].toInt() and 0x0F
        if (rcode != 0 && rcode != 3) {
            return DohReply(code = "DNS_RCODE_$rcode", elapsedMs = elapsedMs, error = "DNS error $rcode")
        }
        val addresses = DnsWireCodec.extractAnswers(bytes)
            .filter { it.type == DnsWireCodec.TYPE_A || it.type == DnsWireCodec.TYPE_AAAA }
            .map { it.address }
        return DohReply(code = "DNS_OK", wireBytes = bytes, addresses = addresses, elapsedMs = elapsedMs)
    }
}
