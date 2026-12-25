package com.mrdex.companion.settings

import android.content.Context
import androidx.core.content.edit
import com.mrdex.companion.protocol.Protocol
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

data class PrefsState(
    val onboarded: Boolean = false,
    /** When false (default) the server listens on loopback only, reachable through USB via adb forward. */
    val allowLan: Boolean = false,
    val requireApproval: Boolean = false,
    val allowChanges: Boolean = true,
    val allowDelete: Boolean = false,
    val port: Int = Protocol.DEFAULT_PORT,
)

class Prefs(context: Context) {
    private val sp = context.getSharedPreferences("mrdex_prefs", Context.MODE_PRIVATE)
    private val _state = MutableStateFlow(read())
    val state: StateFlow<PrefsState> = _state.asStateFlow()

    private fun read() = PrefsState(
        onboarded = sp.getBoolean("onboarded", false),
        allowLan = sp.getBoolean("allowLan", false),
        requireApproval = sp.getBoolean("requireApproval", false),
        allowChanges = sp.getBoolean("allowChanges", true),
        allowDelete = sp.getBoolean("allowDelete", false),
        port = sp.getInt("port", Protocol.DEFAULT_PORT).coerceIn(1024, 65535),
    )

    @Synchronized
    fun update(block: (PrefsState) -> PrefsState) {
        val next = block(_state.value)
        sp.edit {
            putBoolean("onboarded", next.onboarded)
            putBoolean("allowLan", next.allowLan)
            putBoolean("requireApproval", next.requireApproval)
            putBoolean("allowChanges", next.allowChanges)
            putBoolean("allowDelete", next.allowDelete)
            putInt("port", next.port)
        }
        _state.value = next
    }
}
