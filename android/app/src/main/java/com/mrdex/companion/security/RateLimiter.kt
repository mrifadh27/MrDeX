package com.mrdex.companion.security

/**
 * Sliding-window failure limiter. After [maxFailures] failures inside [windowMs] the key is blocked for
 * [blockMs]. Used per remote address for handshake, authorization and pairing failures.
 */
class RateLimiter(
    private val maxFailures: Int,
    private val windowMs: Long,
    private val blockMs: Long,
    private val clock: () -> Long = { System.currentTimeMillis() },
) {
    private class Entry {
        val failures = ArrayDeque<Long>()
        var blockedUntil = 0L
    }

    private val entries = HashMap<String, Entry>()

    @Synchronized
    fun isBlocked(key: String): Boolean {
        val e = entries[key] ?: return false
        return clock() < e.blockedUntil
    }

    @Synchronized
    fun recordFailure(key: String) {
        val now = clock()
        val e = entries.getOrPut(key) { Entry() }
        e.failures.addLast(now)
        while (e.failures.isNotEmpty() && now - e.failures.first() > windowMs) e.failures.removeFirst()
        if (e.failures.size >= maxFailures) {
            e.blockedUntil = now + blockMs
            e.failures.clear()
        }
        if (entries.size > 1024) {
            entries.entries.removeAll { it.value.blockedUntil < now && it.value.failures.isEmpty() }
        }
    }

    @Synchronized
    fun recordSuccess(key: String) {
        entries.remove(key)
    }
}
