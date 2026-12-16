package com.aidns.android

import com.aidns.android.core.AddressKind
import com.aidns.android.core.AddressPolicy
import com.aidns.android.core.AnswerSanity
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class AddressPolicyTest {
    @Test
    fun classifiesSpecialAndPublicAddresses() {
        assertEquals(AddressKind.LOOPBACK, AddressPolicy.classify("127.0.0.1"))
        assertEquals(AddressKind.PRIVATE, AddressPolicy.classify("10.0.0.1"))
        assertEquals(AddressKind.PRIVATE, AddressPolicy.classify("192.168.1.1"))
        assertEquals(AddressKind.SHARED, AddressPolicy.classify("100.64.0.1"))
        assertEquals(AddressKind.BENCHMARK, AddressPolicy.classify("198.18.0.1"))
        assertEquals(AddressKind.UNSPECIFIED, AddressPolicy.classify("0.0.0.0"))
        assertEquals(AddressKind.GLOBAL_UNICAST, AddressPolicy.classify("91.218.247.249"))
        assertEquals(AddressKind.GLOBAL_UNICAST, AddressPolicy.classify("1.1.1.1"))
    }

    @Test
    fun rejectsBogusAnswersAndAcceptsPublicDestinations() {
        assertTrue(AnswerSanity.isBogus("127.0.0.1"))
        assertTrue(AnswerSanity.isBogus("198.18.0.5"))
        assertTrue(AnswerSanity.isBogus("10.111.222.2"))
        assertTrue(AnswerSanity.isBogus("0.0.0.0"))
        assertFalse(AnswerSanity.isBogus("91.218.247.249"))

        assertTrue(AddressPolicy.isProtectedDestination("91.218.247.249"))
        assertFalse(AddressPolicy.isProtectedDestination("192.168.0.10"))
    }
}
