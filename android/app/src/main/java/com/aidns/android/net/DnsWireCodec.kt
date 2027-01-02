package com.aidns.android.net

import java.io.ByteArrayOutputStream
import java.net.InetAddress

data class DnsQuestion(
    val transactionId: Int,
    val qname: String,
    val qtype: Int,
    val qclass: Int
)

data class DnsAnswerRecord(
    val type: Int,
    val ttlSeconds: Int,
    val address: String
)

data class Ipv4UdpPacket(
    val srcIp: ByteArray,
    val dstIp: ByteArray,
    val srcPort: Int,
    val dstPort: Int,
    val payload: ByteArray
)

data class Ipv4TcpSynPacket(
    val srcIp: ByteArray,
    val dstIp: ByteArray,
    val srcPort: Int,
    val dstPort: Int,
    val seqNum: Long
)

/**
 * Pure-Kotlin RFC 1035 DNS wire codec + IPv4/UDP/TCP packet framing for the DNS-only TUN.
 */
object DnsWireCodec {
    const val TYPE_A = 1
    const val TYPE_AAAA = 28
    const val CLASS_IN = 1
    const val PROTO_TCP = 6
    const val PROTO_UDP = 17

    fun buildQuery(domain: String, qtype: Int = TYPE_A, transactionId: Int = 0): ByteArray {
        val out = ByteArrayOutputStream(64)
        out.write((transactionId shr 8) and 0xFF)
        out.write(transactionId and 0xFF)
        // Flags: RD=1 (0x0100)
        out.write(0x01)
        out.write(0x00)
        // QDCOUNT = 1, ANCOUNT = 0, NSCOUNT = 0, ARCOUNT = 0
        out.write(0x00); out.write(0x01)
        out.write(0x00); out.write(0x00)
        out.write(0x00); out.write(0x00)
        out.write(0x00); out.write(0x00)

        val clean = domain.trim().trimEnd('.')
        for (label in clean.split('.')) {
            if (label.isEmpty()) continue
            val bytes = label.toByteArray(Charsets.US_ASCII)
            require(bytes.size <= 63) { "DNS label too long: $label" }
            out.write(bytes.size and 0xFF)
            out.write(bytes)
        }
        out.write(0x00)
        out.write((qtype shr 8) and 0xFF)
        out.write(qtype and 0xFF)
        out.write(0x00); out.write(CLASS_IN)
        return out.toByteArray()
    }

    fun parseQuestion(packet: ByteArray): DnsQuestion? {
        if (packet.size < 17) return null
        val id = u16(packet, 0)
        val qdCount = u16(packet, 4)
        if (qdCount < 1) return null
        val (name, nextOffset) = readName(packet, 12) ?: return null
        if (nextOffset + 4 > packet.size) return null
        val qtype = u16(packet, nextOffset)
        val qclass = u16(packet, nextOffset + 2)
        return DnsQuestion(id, name, qtype, qclass)
    }

    fun extractAnswers(response: ByteArray): List<DnsAnswerRecord> {
        if (response.size < 12) return emptyList()
        val rcode = response[3].toInt() and 0x0F
        if (rcode != 0) return emptyList()
        val qdCount = u16(response, 4)
        val anCount = u16(response, 6)
        var offset = 12
        for (i in 0 until qdCount) {
            val (_, next) = readName(response, offset) ?: return emptyList()
            offset = next + 4
            if (offset > response.size) return emptyList()
        }
        val answers = ArrayList<DnsAnswerRecord>(anCount)
        for (i in 0 until anCount) {
            val (_, afterName) = readName(response, offset) ?: break
            if (afterName + 10 > response.size) break
            val type = u16(response, afterName)
            val ttl = u32(response, afterName + 4).toInt().coerceAtLeast(1)
            val rdLength = u16(response, afterName + 8)
            val rdataStart = afterName + 10
            if (rdataStart + rdLength > response.size) break
            if (type == TYPE_A && rdLength == 4) {
                val ip = InetAddress.getByAddress(response.copyOfRange(rdataStart, rdataStart + 4)).hostAddress
                if (ip != null) answers.add(DnsAnswerRecord(TYPE_A, ttl, ip))
            } else if (type == TYPE_AAAA && rdLength == 16) {
                val ip = InetAddress.getByAddress(response.copyOfRange(rdataStart, rdataStart + 16)).hostAddress
                if (ip != null) answers.add(DnsAnswerRecord(TYPE_AAAA, ttl, ip))
            }
            offset = rdataStart + rdLength
        }
        return answers
    }

    fun rewriteTransactionId(response: ByteArray, newId: Int): ByteArray {
        if (response.size < 2) return response
        val copy = response.copyOf()
        copy[0] = ((newId shr 8) and 0xFF).toByte()
        copy[1] = (newId and 0xFF).toByte()
        return copy
    }

    /** A copy in which no record may be kept longer than [maxSeconds]. */
    fun limitTtl(response: ByteArray, maxSeconds: Int): ByteArray {
        if (response.size < 12) return response
        val copy = response.copyOf()
        var offset = 12
        for (i in 0 until u16(copy, 4)) {
            offset = (readName(copy, offset) ?: return copy).second + 4
        }
        for (i in 0 until u16(copy, 6) + u16(copy, 8) + u16(copy, 10)) {
            val afterName = (readName(copy, offset) ?: return copy).second
            if (afterName + 10 > copy.size) return copy
            val isOpt = u16(copy, afterName) == 41 // its TTL field holds flags
            if (!isOpt && u32(copy, afterName + 4) > maxSeconds) writeU32(copy, afterName + 4, maxSeconds.toLong())
            offset = afterName + 10 + u16(copy, afterName + 8)
        }
        return copy
    }

    fun synthesizeError(query: ByteArray, rcode: Int = 2): ByteArray? {
        if (query.size < 12) return null
        val parsed = parseQuestion(query) ?: return null
        val (_, endOfQname) = readName(query, 12) ?: return null
        val questionEnd = (endOfQname + 4).coerceAtMost(query.size)
        val out = ByteArray(questionEnd)
        System.arraycopy(query, 0, out, 0, questionEnd)
        // QR=1, keep RD bit from query, RA=1, set RCODE
        val rd = query[2].toInt() and 0x01
        out[2] = (0x80 or rd).toByte()
        out[3] = (0x80 or (rcode and 0x0F)).toByte()
        out[4] = 0; out[5] = 1
        out[6] = 0; out[7] = 0
        out[8] = 0; out[9] = 0
        out[10] = 0; out[11] = 0
        return out
    }

    fun parseIpv4Udp(packet: ByteArray, length: Int): Ipv4UdpPacket? {
        if (length < 28 || length > packet.size) return null
        val version = (packet[0].toInt() ushr 4) and 0x0F
        if (version != 4) return null
        val ihl = (packet[0].toInt() and 0x0F) * 4
        if (ihl < 20 || ihl + 8 > length) return null
        if ((packet[9].toInt() and 0xFF) != PROTO_UDP) return null
        val totalLen = u16(packet, 2).coerceAtMost(length)
        if (ihl + 8 > totalLen) return null
        val srcIp = packet.copyOfRange(12, 16)
        val dstIp = packet.copyOfRange(16, 20)
        val srcPort = u16(packet, ihl)
        val dstPort = u16(packet, ihl + 2)
        val udpLen = u16(packet, ihl + 4)
        val payloadStart = ihl + 8
        val payloadEnd = (ihl + udpLen).coerceAtMost(totalLen)
        if (payloadEnd <= payloadStart) return null
        return Ipv4UdpPacket(
            srcIp = srcIp,
            dstIp = dstIp,
            srcPort = srcPort,
            dstPort = dstPort,
            payload = packet.copyOfRange(payloadStart, payloadEnd)
        )
    }

    fun buildIpv4UdpResponse(
        srcIp: ByteArray,
        dstIp: ByteArray,
        srcPort: Int,
        dstPort: Int,
        payload: ByteArray
    ): ByteArray {
        val udpLen = 8 + payload.size
        val totalLen = 20 + udpLen
        val pkt = ByteArray(totalLen)
        // IPv4 header
        pkt[0] = 0x45.toByte()
        pkt[1] = 0x00
        writeU16(pkt, 2, totalLen)
        pkt[4] = 0x00; pkt[5] = 0x01
        pkt[6] = 0x40; pkt[7] = 0x00 // DF
        pkt[8] = 64 // TTL
        pkt[9] = PROTO_UDP.toByte()
        System.arraycopy(srcIp, 0, pkt, 12, 4)
        System.arraycopy(dstIp, 0, pkt, 16, 4)
        writeU16(pkt, 10, ipChecksum(pkt, 0, 20))

        // UDP header
        writeU16(pkt, 20, srcPort)
        writeU16(pkt, 22, dstPort)
        writeU16(pkt, 24, udpLen)
        writeU16(pkt, 26, 0)
        System.arraycopy(payload, 0, pkt, 28, payload.size)
        val udpCsum = transportChecksum(srcIp, dstIp, PROTO_UDP, pkt, 20, udpLen)
        writeU16(pkt, 26, if (udpCsum == 0) 0xFFFF else udpCsum)
        return pkt
    }

    fun parseIpv4TcpSyn(packet: ByteArray, length: Int): Ipv4TcpSynPacket? {
        if (length < 40 || length > packet.size) return null
        val version = (packet[0].toInt() ushr 4) and 0x0F
        if (version != 4) return null
        val ihl = (packet[0].toInt() and 0x0F) * 4
        if (ihl < 20 || ihl + 20 > length) return null
        if ((packet[9].toInt() and 0xFF) != PROTO_TCP) return null
        val flags = packet[ihl + 13].toInt() and 0xFF
        val isSyn = (flags and 0x02) != 0 && (flags and 0x10) == 0
        if (!isSyn) return null
        return Ipv4TcpSynPacket(
            srcIp = packet.copyOfRange(12, 16),
            dstIp = packet.copyOfRange(16, 20),
            srcPort = u16(packet, ihl),
            dstPort = u16(packet, ihl + 2),
            seqNum = u32(packet, ihl + 4)
        )
    }

    fun buildIpv4TcpRstAck(syn: Ipv4TcpSynPacket): ByteArray {
        val totalLen = 40
        val pkt = ByteArray(totalLen)
        pkt[0] = 0x45.toByte()
        writeU16(pkt, 2, totalLen)
        pkt[6] = 0x40
        pkt[8] = 64
        pkt[9] = PROTO_TCP.toByte()
        // Swap src and dst
        System.arraycopy(syn.dstIp, 0, pkt, 12, 4)
        System.arraycopy(syn.srcIp, 0, pkt, 16, 4)
        writeU16(pkt, 10, ipChecksum(pkt, 0, 20))

        writeU16(pkt, 20, syn.dstPort)
        writeU16(pkt, 22, syn.srcPort)
        writeU32(pkt, 24, 0L)
        writeU32(pkt, 28, (syn.seqNum + 1L) and 0xFFFFFFFFL)
        pkt[32] = 0x50.toByte() // 20-byte TCP header
        pkt[33] = 0x14.toByte() // RST | ACK
        writeU16(pkt, 40 - 20 + 14, 0) // window 0
        val tcpCsum = transportChecksum(syn.dstIp, syn.srcIp, PROTO_TCP, pkt, 20, 20)
        writeU16(pkt, 36, tcpCsum)
        return pkt
    }

    internal fun readName(buf: ByteArray, startOffset: Int): Pair<String, Int>? {
        var offset = startOffset
        var endOffset = -1
        var jumps = 0
        val sb = StringBuilder()
        while (offset < buf.size) {
            val len = buf[offset].toInt() and 0xFF
            if (len == 0) {
                if (endOffset == -1) endOffset = offset + 1
                return sb.toString() to endOffset
            }
            if ((len and 0xC0) == 0xC0) {
                if (offset + 1 >= buf.size) return null
                if (endOffset == -1) endOffset = offset + 2
                val ptr = ((len and 0x3F) shl 8) or (buf[offset + 1].toInt() and 0xFF)
                if (ptr >= buf.size || ++jumps > 16) return null
                offset = ptr
            } else {
                offset++
                if (offset + len > buf.size) return null
                if (sb.isNotEmpty()) sb.append('.')
                sb.append(String(buf, offset, len, Charsets.US_ASCII))
                offset += len
            }
        }
        return null
    }

    internal fun ipChecksum(buf: ByteArray, offset: Int, len: Int): Int {
        var sum = 0L
        var i = offset
        while (i < offset + len - 1) {
            sum += u16(buf, i)
            i += 2
        }
        if (len % 2 != 0) {
            sum += (buf[offset + len - 1].toInt() and 0xFF) shl 8
        }
        while ((sum ushr 16) != 0L) {
            sum = (sum and 0xFFFF) + (sum ushr 16)
        }
        return (sum.inv() and 0xFFFF).toInt()
    }

    internal fun transportChecksum(
        srcIp: ByteArray,
        dstIp: ByteArray,
        proto: Int,
        buf: ByteArray,
        offset: Int,
        len: Int
    ): Int {
        var sum = 0L
        sum += u16(srcIp, 0) + u16(srcIp, 2)
        sum += u16(dstIp, 0) + u16(dstIp, 2)
        sum += proto.toLong()
        sum += len.toLong()
        var i = offset
        while (i < offset + len - 1) {
            sum += u16(buf, i)
            i += 2
        }
        if (len % 2 != 0) {
            sum += (buf[offset + len - 1].toInt() and 0xFF) shl 8
        }
        while ((sum ushr 16) != 0L) {
            sum = (sum and 0xFFFF) + (sum ushr 16)
        }
        return (sum.inv() and 0xFFFF).toInt()
    }

    private fun u16(b: ByteArray, off: Int): Int =
        ((b[off].toInt() and 0xFF) shl 8) or (b[off + 1].toInt() and 0xFF)

    private fun u32(b: ByteArray, off: Int): Long =
        ((b[off].toLong() and 0xFF) shl 24) or
            ((b[off + 1].toLong() and 0xFF) shl 16) or
            ((b[off + 2].toLong() and 0xFF) shl 8) or
            (b[off + 3].toLong() and 0xFF)

    private fun writeU16(b: ByteArray, off: Int, value: Int) {
        b[off] = ((value ushr 8) and 0xFF).toByte()
        b[off + 1] = (value and 0xFF).toByte()
    }

    private fun writeU32(b: ByteArray, off: Int, value: Long) {
        b[off] = ((value ushr 24) and 0xFF).toByte()
        b[off + 1] = ((value ushr 16) and 0xFF).toByte()
        b[off + 2] = ((value ushr 8) and 0xFF).toByte()
        b[off + 3] = (value and 0xFF).toByte()
    }
}
