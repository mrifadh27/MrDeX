package com.mrdex.companion.security

import com.mrdex.companion.diagnostics.DiagnosticsLog
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.serialization.Serializable
import kotlinx.serialization.builtins.ListSerializer
import kotlinx.serialization.json.Json

@Serializable
data class TrustedComputer(
    val fingerprintHex: String,
    val name: String,
    val pairedAtMs: Long,
    val lastSeenMs: Long = 0L,
    val lastAddress: String = "",
)

/** The set of computers the owner has explicitly paired. Stored encrypted; revocation is immediate. */
class TrustedComputers(private val store: SecureStore, private val log: DiagnosticsLog) {
    private val serializer = ListSerializer(TrustedComputer.serializer())
    private val json = Json

    private val _computers = MutableStateFlow(load())
    val computers: StateFlow<List<TrustedComputer>> = _computers.asStateFlow()

    private fun load(): List<TrustedComputer> {
        val bytes = store.read(FILE) ?: return emptyList()
        return try {
            json.decodeFromString(serializer, bytes.toString(Charsets.UTF_8))
        } catch (e: Exception) {
            log.w("Trusted computer list could not be read; starting with an empty list")
            emptyList()
        }
    }

    private fun persist(list: List<TrustedComputer>) {
        store.write(FILE, json.encodeToString(serializer, list).toByteArray(Charsets.UTF_8))
        _computers.value = list
    }

    @Synchronized
    fun isTrusted(fingerprintHex: String): Boolean =
        _computers.value.any { it.fingerprintHex == fingerprintHex.lowercase() }

    @Synchronized
    fun add(computer: TrustedComputer) {
        val normalized = computer.copy(fingerprintHex = computer.fingerprintHex.lowercase())
        persist(_computers.value.filter { it.fingerprintHex != normalized.fingerprintHex } + normalized)
    }

    @Synchronized
    fun remove(fingerprintHex: String) {
        persist(_computers.value.filter { it.fingerprintHex != fingerprintHex.lowercase() })
    }

    @Synchronized
    fun removeAll() = persist(emptyList())

    @Synchronized
    fun touch(fingerprintHex: String, address: String, nowMs: Long = System.currentTimeMillis()) {
        val fp = fingerprintHex.lowercase()
        persist(_computers.value.map { if (it.fingerprintHex == fp) it.copy(lastSeenMs = nowMs, lastAddress = address) else it })
    }

    private companion object {
        const val FILE = "trusted.bin"
    }
}
