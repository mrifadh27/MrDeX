package com.mrdex.companion.diagnostics

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class LogSanitizerTest {
    @Test
    fun masksTheLastOctetOfIpv4Addresses() {
        assertEquals("connection from 192.168.1.x port 5555", LogSanitizer.sanitize("connection from 192.168.1.57 port 5555"))
    }

    @Test
    fun shortensLongHexIdentifiers() {
        val fingerprint = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
        assertEquals("pinned 01234567...", LogSanitizer.sanitize("pinned $fingerprint"))
    }

    @Test
    fun keepsShortHexAndOrdinaryText() {
        assertEquals("code 0xdeadbeef ok", LogSanitizer.sanitize("code 0xdeadbeef ok"))
        assertEquals("deadbeef", LogSanitizer.sanitize("deadbeef"))
    }

    @Test
    fun replacesControlCharacters() {
        val out = LogSanitizer.sanitize("line1\nline2\r\u0000end")
        assertFalse(out.any { it.code < 0x20 || it.code == 0x7F })
        assertTrue(out.startsWith("line1 line2"))
    }

    @Test
    fun capsLineLength() {
        val out = LogSanitizer.sanitize("x".repeat(2000))
        assertEquals(503, out.length)
        assertTrue(out.endsWith("..."))
    }
}
