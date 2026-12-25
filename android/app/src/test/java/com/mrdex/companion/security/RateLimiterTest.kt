package com.mrdex.companion.security

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class RateLimiterTest {
    private var now = 1_000_000L
    private fun limiter() = RateLimiter(maxFailures = 3, windowMs = 1_000, blockMs = 500, clock = { now })

    @Test
    fun blocksAfterTheLimitAndUnblocksAfterTheBlockPeriod() {
        val l = limiter()
        l.recordFailure("a"); l.recordFailure("a")
        assertFalse(l.isBlocked("a"))
        l.recordFailure("a")
        assertTrue(l.isBlocked("a"))

        now += 499
        assertTrue(l.isBlocked("a"))
        now += 1
        assertFalse(l.isBlocked("a"))
    }

    @Test
    fun failuresOutsideTheWindowDoNotAccumulate() {
        val l = limiter()
        l.recordFailure("a")
        now += 600
        l.recordFailure("a")
        now += 600 // the first failure is now 1200 ms old and falls out of the 1000 ms window
        l.recordFailure("a")
        assertFalse(l.isBlocked("a"))
    }

    @Test
    fun keysAreIndependent() {
        val l = limiter()
        repeat(3) { l.recordFailure("a") }
        assertTrue(l.isBlocked("a"))
        assertFalse(l.isBlocked("b"))
    }

    @Test
    fun successClearsTheFailureCount() {
        val l = limiter()
        l.recordFailure("a"); l.recordFailure("a")
        l.recordSuccess("a")
        l.recordFailure("a"); l.recordFailure("a")
        assertFalse(l.isBlocked("a"))
    }
}
