package com.aidns.android

import com.aidns.android.net.DnsWireCodec
import com.aidns.android.net.Ipv4TcpSynPacket
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test

class DnsWireCodecTest {
    @Test
    fun roundTripsDnsQueryAndParsesResponse() {
        val query = DnsWireCodec.buildQuery("api.anthropic.com", DnsWireCodec.TYPE_A, 0x1234)
        val parsed = DnsWireCodec.parseQuestion(query)
        assertNotNull(parsed)
        assertEquals(0x1234, parsed!!.transactionId)
        assertEquals("api.anthropic.com", parsed.qname)
        assertEquals(DnsWireCodec.TYPE_A, parsed.qtype)

        // Wrap into IPv4/UDP and parse back
        val src = byteArrayOf(10, 111, 222.toByte(), 1)
        val dst = byteArrayOf(10, 111, 222.toByte(), 2)
        val udpPkt = DnsWireCodec.buildIpv4UdpResponse(src, dst, 51234, 53, query)
        val unpacked = DnsWireCodec.parseIpv4Udp(udpPkt, udpPkt.size)
        assertNotNull(unpacked)
        assertEquals(51234, unpacked!!.srcPort)
        assertEquals(53, unpacked.dstPort)
        assertArrayEquals(query, unpacked.payload)
    }

    @Test
    fun extractsAnswerRecordsAndSynthesizesServFail() {
        // Minimal DNS response for "a.co" -> 91.218.247.249 with compression pointer 0xC00C
        val resp = byteArrayOf(
            0x12, 0x34, 0x81.toByte(), 0x80.toByte(),
            0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00,
            0x01, 'a'.code.toByte(), 0x02, 'c'.code.toByte(), 'o'.code.toByte(), 0x00,
            0x00, 0x01, 0x00, 0x01,
            0xC0.toByte(), 0x0C,
            0x00, 0x01, 0x00, 0x01,
            0x00, 0x00, 0x00, 0x3C,
            0x00, 0x04,
            91, 218.toByte(), 247.toByte(), 249.toByte()
        )
        val answers = DnsWireCodec.extractAnswers(resp)
        assertEquals(1, answers.size)
        assertEquals("91.218.247.249", answers[0].address)
        assertEquals(60, answers[0].ttlSeconds)

        val limited = DnsWireCodec.limitTtl(resp, 10)
        assertEquals(10, DnsWireCodec.extractAnswers(limited)[0].ttlSeconds)
        assertEquals("91.218.247.249", DnsWireCodec.extractAnswers(limited)[0].address)
        assertArrayEquals(resp, DnsWireCodec.limitTtl(resp, 60))
        assertEquals(60, DnsWireCodec.extractAnswers(resp)[0].ttlSeconds)
        for (cut in 0..resp.size) DnsWireCodec.limitTtl(resp.copyOf(cut), 10) // a broken packet must not crash

        val rewritten = DnsWireCodec.rewriteTransactionId(resp, 0xABCD)
        assertEquals(0xAB.toByte(), rewritten[0])
        assertEquals(0xCD.toByte(), rewritten[1])

        val query = DnsWireCodec.buildQuery("claude.ai", DnsWireCodec.TYPE_A, 0x5555)
        val servFail = DnsWireCodec.synthesizeError(query, rcode = 2)
        assertNotNull(servFail)
        assertEquals(2, servFail!![3].toInt() and 0x0F)
        assertTrue((servFail[2].toInt() and 0x80) != 0)
    }

    @Test
    fun buildsValidTcpRstAckForPort853() {
        val syn = Ipv4TcpSynPacket(
            srcIp = byteArrayOf(10, 111, 222.toByte(), 1),
            dstIp = byteArrayOf(10, 111, 222.toByte(), 2),
            srcPort = 40000,
            dstPort = 853,
            seqNum = 1000L
        )
        val rst = DnsWireCodec.buildIpv4TcpRstAck(syn)
        assertEquals(40, rst.size)
        assertEquals(0x14, rst[33].toInt() and 0xFF) // RST + ACK
    }
}
