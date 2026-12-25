package com.mrdex.companion.server

import com.mrdex.companion.diagnostics.DiagnosticsLog
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeoutOrNull
import java.util.UUID
import java.util.concurrent.atomic.AtomicLong

/** A live authenticated connection from a paired computer. The owner can end it at any time. */
class ActiveSession(
    val id: String,
    val computerName: String,
    val fingerprintHex: String,
    val address: String,
    val startedAtMs: Long,
    private val closer: (reason: String) -> Unit,
) {
    val bytesIn = AtomicLong()
    val bytesOut = AtomicLong()

    @Volatile
    var terminated = false
        private set

    /** [reason] is one of: owner_request, service_stopped, trust_revoked, idle_timeout. */
    fun terminate(reason: String) {
        if (terminated) return
        terminated = true
        closer(reason)
    }
}

class PendingApproval(
    val computerName: String,
    val address: String,
    val decision: CompletableDeferred<Boolean>,
)

class SessionRegistry(private val log: DiagnosticsLog, private val maxSessions: Int = 2) {
    private val _sessions = MutableStateFlow<List<ActiveSession>>(emptyList())
    val sessions: StateFlow<List<ActiveSession>> = _sessions.asStateFlow()

    private val _pending = MutableStateFlow<PendingApproval?>(null)
    val pendingApproval: StateFlow<PendingApproval?> = _pending.asStateFlow()

    @Synchronized
    fun register(
        computerName: String,
        fingerprintHex: String,
        address: String,
        closer: (String) -> Unit,
    ): ActiveSession? {
        if (_sessions.value.size >= maxSessions) return null
        val session = ActiveSession(UUID.randomUUID().toString(), computerName, fingerprintHex, address, System.currentTimeMillis(), closer)
        _sessions.value = _sessions.value + session
        log.i("Session started with a paired computer from $address")
        return session
    }

    @Synchronized
    fun unregister(id: String) {
        val before = _sessions.value
        _sessions.value = before.filter { it.id != id }
        if (before.size != _sessions.value.size) log.i("Session ended")
    }

    fun terminateAll(reason: String) {
        _sessions.value.forEach { it.terminate(reason) }
    }

    fun terminateByFingerprint(fingerprintHex: String, reason: String) {
        _sessions.value.filter { it.fingerprintHex == fingerprintHex.lowercase() }.forEach { it.terminate(reason) }
    }

    /** Blocks the calling connection thread until the owner answers, or [timeoutMs] passes (= decline). */
    fun awaitApproval(computerName: String, address: String, timeoutMs: Long): Boolean {
        val request = PendingApproval(computerName, address, CompletableDeferred())
        synchronized(this) {
            if (_pending.value != null) return false // one prompt at a time; others are declined
            _pending.value = request
        }
        return try {
            runBlocking { withTimeoutOrNull(timeoutMs) { request.decision.await() } } ?: false
        } finally {
            synchronized(this) { if (_pending.value === request) _pending.value = null }
        }
    }

    fun answerApproval(allow: Boolean) {
        _pending.value?.decision?.complete(allow)
    }
}
