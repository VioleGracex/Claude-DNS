package com.aidns.android.core

import java.net.Inet4Address
import java.net.Inet6Address
import java.net.InetAddress

enum class AddressKind {
    INVALID,
    GLOBAL_UNICAST,
    THIS_NETWORK,
    UNSPECIFIED,
    LOOPBACK,
    PRIVATE,
    SHARED,
    LINK_LOCAL,
    MULTICAST,
    RESERVED,
    DOCUMENTATION,
    BENCHMARK,
    PROTOCOL,
    AS112,
    AMT,
    ORCHID,
    DRONE_IDENTIFIER,
    DEPRECATED_RELAY,
    TEREDO,
    SIX_TO_FOUR,
    IPV4_MAPPED,
    IPV4_COMPATIBLE,
    NAT64,
    NAT64_LOCAL,
    DISCARD,
    DUMMY,
    SEGMENT_ROUTING,
    SITE_LOCAL,
    SERVICE_CONTINUITY,
    PCP_ANYCAST,
    TURN_ANYCAST,
    DNS_SD_ANYCAST,
    NAT64_DISCOVERY,
    RELAY_6A44,
    LIMITED_BROADCAST
}

/**
 * Port of Windows AnswerSanity.cs / AddressPolicy:
 * Classifies IPv4 and IPv6 addresses according to IANA special-purpose registries
 * and rejects loopback, private, CGNAT, link-local, multicast, and 198.18.0.0/15 fake-IP answers.
 */
object AddressPolicy {
    private data class Range(val network: ByteArray, val bits: Int, val kind: AddressKind)

    private val ipv4Pattern = Regex("""^(\d{1,3}\.){3}\d{1,3}$""")

    private fun r(cidrIp: String, bits: Int, kind: AddressKind): Range =
        Range(parseNumeric(cidrIp)!!.address, bits, kind)

    private val specialRanges: List<Range> = listOf(
        r("0.0.0.0", 32, AddressKind.UNSPECIFIED),
        r("0.0.0.0", 8, AddressKind.THIS_NETWORK),
        r("10.0.0.0", 8, AddressKind.PRIVATE),
        r("100.64.0.0", 10, AddressKind.SHARED),
        r("127.0.0.0", 8, AddressKind.LOOPBACK),
        r("169.254.0.0", 16, AddressKind.LINK_LOCAL),
        r("172.16.0.0", 12, AddressKind.PRIVATE),
        r("192.0.0.0", 24, AddressKind.PROTOCOL),
        r("192.0.0.0", 29, AddressKind.SERVICE_CONTINUITY),
        r("192.0.0.8", 32, AddressKind.DUMMY),
        r("192.0.0.9", 32, AddressKind.PCP_ANYCAST),
        r("192.0.0.10", 32, AddressKind.TURN_ANYCAST),
        r("192.0.0.170", 31, AddressKind.NAT64_DISCOVERY),
        r("192.0.2.0", 24, AddressKind.DOCUMENTATION),
        r("192.31.196.0", 24, AddressKind.AS112),
        r("192.52.193.0", 24, AddressKind.AMT),
        r("192.88.99.0", 24, AddressKind.DEPRECATED_RELAY),
        r("192.88.99.2", 32, AddressKind.RELAY_6A44),
        r("192.168.0.0", 16, AddressKind.PRIVATE),
        r("192.175.48.0", 24, AddressKind.AS112),
        r("198.18.0.0", 15, AddressKind.BENCHMARK),
        r("198.51.100.0", 24, AddressKind.DOCUMENTATION),
        r("203.0.113.0", 24, AddressKind.DOCUMENTATION),
        r("224.0.0.0", 4, AddressKind.MULTICAST),
        r("240.0.0.0", 4, AddressKind.RESERVED),
        r("255.255.255.255", 32, AddressKind.LIMITED_BROADCAST),
        r("::", 128, AddressKind.UNSPECIFIED),
        r("::1", 128, AddressKind.LOOPBACK),
        r("::", 96, AddressKind.IPV4_COMPATIBLE),
        Range(byteArrayOf(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, -1, -1, 0, 0, 0, 0), 96, AddressKind.IPV4_MAPPED),
        r("64:ff9b::", 96, AddressKind.NAT64),
        r("64:ff9b:1::", 48, AddressKind.NAT64_LOCAL),
        r("100::", 64, AddressKind.DISCARD),
        r("100:0:0:1::", 64, AddressKind.DUMMY),
        r("2001::", 23, AddressKind.PROTOCOL),
        r("2001:1::1", 128, AddressKind.PCP_ANYCAST),
        r("2001:1::2", 128, AddressKind.TURN_ANYCAST),
        r("2001:1::3", 128, AddressKind.DNS_SD_ANYCAST),
        r("2001::", 32, AddressKind.TEREDO),
        r("2001:2::", 48, AddressKind.BENCHMARK),
        r("2001:3::", 32, AddressKind.AMT),
        r("2001:4:112::", 48, AddressKind.AS112),
        r("2001:10::", 28, AddressKind.ORCHID),
        r("2001:20::", 28, AddressKind.ORCHID),
        r("2001:30::", 28, AddressKind.DRONE_IDENTIFIER),
        r("2001:db8::", 32, AddressKind.DOCUMENTATION),
        r("2002::", 16, AddressKind.SIX_TO_FOUR),
        r("2620:4f:8000::", 48, AddressKind.AS112),
        r("3fff::", 20, AddressKind.DOCUMENTATION),
        r("5f00::", 16, AddressKind.SEGMENT_ROUTING),
        r("fc00::", 7, AddressKind.PRIVATE),
        r("fe80::", 10, AddressKind.LINK_LOCAL),
        r("fec0::", 10, AddressKind.SITE_LOCAL),
        r("ff00::", 8, AddressKind.MULTICAST)
    ).sortedByDescending { it.bits }

    fun isIpLiteral(text: String?): Boolean {
        if (text.isNullOrBlank()) return false
        val t = text.trim().removePrefix("[").removeSuffix("]")
        if (ipv4Pattern.matches(t)) {
            val parts = t.split('.')
            return parts.all { it.toIntOrNull()?.let { n -> n in 0..255 } == true }
        }
        return t.contains(':') && parseNumeric(t) != null
    }

    fun parseNumeric(text: String?): InetAddress? {
        if (text.isNullOrBlank()) return null
        val clean = text.trim().removePrefix("[").removeSuffix("]")
        if (clean.contains('%')) return null
        // Avoid DNS lookups by verifying numeric IPv4/IPv6 syntax before InetAddress.getByName
        if (!ipv4Pattern.matches(clean) && !clean.contains(':')) return null
        return runCatching {
            val addr = InetAddress.getByName(clean)
            if (addr is Inet4Address || addr is Inet6Address) addr else null
        }.getOrNull()
    }

    fun classify(ip: InetAddress?): AddressKind {
        if (ip == null || (ip !is Inet4Address && ip !is Inet6Address)) return AddressKind.INVALID
        val bytes = ip.address
        for (range in specialRanges) {
            if (within(bytes, range.network, range.bits)) return range.kind
        }
        return if (bytes.size == 4 || (bytes[0].toInt() and 0xe0) == 0x20) {
            AddressKind.GLOBAL_UNICAST
        } else {
            AddressKind.RESERVED
        }
    }

    fun classify(text: String?): AddressKind = classify(parseNumeric(text))

    private fun unscoped(ip: InetAddress?): Boolean =
        ip != null && (ip !is Inet6Address || ip.scopeId == 0)

    fun isProviderAddress(ip: InetAddress?): Boolean =
        unscoped(ip) && classify(ip) in setOf(AddressKind.GLOBAL_UNICAST, AddressKind.AS112)

    fun isProviderAddress(text: String?): Boolean = isProviderAddress(parseNumeric(text))

    fun isProtectedDestination(ip: InetAddress?): Boolean =
        unscoped(ip) && classify(ip) in setOf(AddressKind.GLOBAL_UNICAST, AddressKind.AS112)

    fun isProtectedDestination(text: String?): Boolean = isProtectedDestination(parseNumeric(text))

    fun isBogusProtectedAnswer(ip: InetAddress?): Boolean = classify(ip) in setOf(
        AddressKind.THIS_NETWORK,
        AddressKind.UNSPECIFIED,
        AddressKind.LOOPBACK,
        AddressKind.PRIVATE,
        AddressKind.SHARED,
        AddressKind.LINK_LOCAL,
        AddressKind.MULTICAST,
        AddressKind.RESERVED,
        AddressKind.SITE_LOCAL,
        AddressKind.LIMITED_BROADCAST,
        AddressKind.BENCHMARK
    )

    /**
     * Anthropic's own network (same ranges as the Windows app). A Smart DNS server must answer with its proxy;
     * this address in an answer means the server, or a provider that intercepts port 53, did not unblock Claude.
     */
    fun isAnthropicOwn(text: String?): Boolean {
        val b = parseNumeric(text)?.address ?: return false
        return within(b, anthropicV4, 23) || within(b, anthropicV6, 48)
    }

    private val anthropicV4 = parseNumeric("160.79.104.0")!!.address
    private val anthropicV6 = parseNumeric("2607:6bc0::")!!.address

    /** Google's front servers (gstatic.com/ipranges/goog.json without the rented cloud, where a proxy may live). */
    private val googleV4 = listOf(
        "64.233.160.0" to 19, "66.102.0.0" to 20, "66.249.64.0" to 19, "72.14.192.0" to 18, "74.125.0.0" to 16,
        "108.177.0.0" to 17, "142.250.0.0" to 15, "172.217.0.0" to 16, "172.253.0.0" to 16, "173.194.0.0" to 16,
        "192.178.0.0" to 15, "209.85.128.0" to 17, "216.58.192.0" to 19, "216.239.32.0" to 19
    ).map { (ip, bits) -> parseNumeric(ip)!!.address to bits }

    const val GEMINI_HOST = "generativelanguage.googleapis.com"

    /** The answer is the service's own address, so the server passed the question on without unblocking it. */
    fun isNotUnblocked(host: String, ip: String?): Boolean {
        if (isAnthropicOwn(ip)) return true
        if (!host.equals(GEMINI_HOST, ignoreCase = true)) return false
        val b = parseNumeric(ip)?.address ?: return false
        return googleV4.any { (net, bits) -> within(b, net, bits) }
    }

    /** Server typed by the user: a public IPv4 address, or null. */
    fun publicIpv4OrNull(text: String?): String? {
        val t = text?.trim().orEmpty()
        if (t.contains(':') || !isIpLiteral(t) || !isProviderAddress(t)) return null
        return t.split('.').joinToString(".") { it.toInt().toString() }
    }

    private fun within(addr: ByteArray, net: ByteArray, bits: Int): Boolean {
        if (addr.size != net.size || bits < 0 || bits > addr.size * 8) return false
        val fullBytes = bits / 8
        for (i in 0 until fullBytes) {
            if (addr[i] != net[i]) return false
        }
        val rem = bits % 8
        if (rem == 0) return true
        val mask = (0xff shl (8 - rem)) and 0xff
        return (addr[fullBytes].toInt() and mask) == (net[fullBytes].toInt() and mask)
    }
}

object AnswerSanity {
    const val CODE = "BOGUS_ANSWER"
    fun isBogus(ip: InetAddress?): Boolean = AddressPolicy.isBogusProtectedAnswer(ip)
    fun isBogus(text: String?): Boolean = AddressPolicy.parseNumeric(text)?.let { isBogus(it) } == true
}
