package com.mrdex.companion.server

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

sealed interface PairingState {
    data object Idle : PairingState
    data class Open(val expiresAtMs: Long, val attemptsLeft: Int) : PairingState
    data class Confirming(val computerName: String, val code: String) : PairingState
    data class Finished(val success: Boolean, val message: String) : PairingState
}

/**
 * Owner-controlled pairing window. Pairing is only possible after the owner taps "Pair with computer",
 * lasts [WINDOW_MS], allows [MAX_ATTEMPTS] attempts, and ends with the owner approving or declining the
 * six-digit code shown on both screens.
 */
class PairingController(private val clock: () -> Long = { System.currentTimeMillis() }) {
    companion object {
        const val WINDOW_MS = 120_000L
        const val MAX_ATTEMPTS = 3
    }

    private val _state = MutableStateFlow<PairingState>(PairingState.Idle)
    val state: StateFlow<PairingState> = _state.asStateFlow()

    private var windowExpiresAt = 0L
    private var attemptsLeft = 0
    private var attemptActive = false
    private var decision: CompletableDeferred<Boolean>? = null

    @Synchronized
    fun open() {
        attemptsLeft = MAX_ATTEMPTS
        attemptActive = false
        windowExpiresAt = clock() + WINDOW_MS
        _state.value = PairingState.Open(windowExpiresAt, attemptsLeft)
    }

    @Synchronized
    fun close() {
        decision?.complete(false)
        decision = null
        attemptActive = false
        val s = _state.value
        if (s is PairingState.Open || s is PairingState.Confirming) _state.value = PairingState.Idle
    }

    /** Call periodically (the UI does, once a second) so an expired window closes itself. */
    @Synchronized
    fun refresh() {
        val s = _state.value
        if (s is PairingState.Open && clock() >= windowExpiresAt && !attemptActive) _state.value = PairingState.Idle
    }

    /** True only while the window is open for a new attempt. Used by the TLS trust manager. */
    @Synchronized
    fun isOpen(): Boolean {
        val s = _state.value
        return s is PairingState.Open && clock() < windowExpiresAt && !attemptActive
    }

    @Synchronized
    fun beginAttempt(): Boolean {
        if (!isOpen() || attemptsLeft <= 0) return false
        attemptActive = true
        return true
    }

    /** Shows the code to the owner and returns a future that completes with their decision. */
    @Synchronized
    fun presentCode(computerName: String, code: String): CompletableDeferred<Boolean> {
        val d = CompletableDeferred<Boolean>()
        decision = d
        _state.value = PairingState.Confirming(computerName, code)
        return d
    }

    @Synchronized
    fun ownerDecision(accepted: Boolean) {
        decision?.complete(accepted)
    }

    @Synchronized
    fun endAttempt(success: Boolean, message: String) {
        attemptActive = false
        decision = null
        if (success) {
            attemptsLeft = 0
            _state.value = PairingState.Finished(true, message)
            return
        }
        attemptsLeft--
        _state.value = if (attemptsLeft > 0 && clock() < windowExpiresAt) {
            PairingState.Open(windowExpiresAt, attemptsLeft)
        } else {
            PairingState.Finished(false, message)
        }
    }

    @Synchronized
    fun acknowledgeResult() {
        if (_state.value is PairingState.Finished) _state.value = PairingState.Idle
    }
}
