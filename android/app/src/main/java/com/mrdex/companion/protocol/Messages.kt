package com.mrdex.companion.protocol

import kotlinx.serialization.KSerializer
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.descriptors.PrimitiveKind
import kotlinx.serialization.descriptors.SerialDescriptor
import kotlinx.serialization.descriptors.StructureKind
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive

@Serializable
data class Hello(
    val protocol: Int,
    val role: String,
    val name: String,
    val appVersion: String,
    val mode: String = "session",
)

@Serializable
data class HelloOk(
    val protocol: Int,
    val name: String,
    val androidVersion: String,
    val sdk: Int,
    val appVersion: String,
    val serverTimeMs: Long,
    val capabilities: List<String>,
)

@Serializable
data class PairMessage(
    val step: String,
    val commit: String? = null,
    val nonce: String? = null,
    val accepted: Boolean? = null,
)

@Serializable
data class RpcRequest(val id: Long, val op: String, val args: JsonObject)

@Serializable
data class RpcError(val code: String, val message: String)

@Serializable
data class RpcResponse(
    val id: Long,
    val ok: Boolean,
    val result: JsonObject? = null,
    val error: RpcError? = null,
)

/** Strict JSON: unknown fields are rejected, matching "additionalProperties": false in the schema. */
object Wire {
    val json = Json {
        ignoreUnknownKeys = false
        encodeDefaults = true
        explicitNulls = false
    }

    fun <T> decode(serializer: KSerializer<T>, payload: ByteArray): T = try {
        // kotlinx.serialization accepts "1" where a number is expected; the protocol does not ("1" is not a number).
        val tree = json.parseToJsonElement(payload.toString(Charsets.UTF_8))
        rejectQuotedNumbers(serializer.descriptor, tree)
        json.decodeFromJsonElement(serializer, tree)
    } catch (e: IllegalArgumentException) { // SerializationException extends IllegalArgumentException
        throw ProtocolException("bad_request", "Malformed message")
    }

    private fun rejectQuotedNumbers(descriptor: SerialDescriptor, element: JsonElement) {
        when (descriptor.kind) {
            PrimitiveKind.BYTE, PrimitiveKind.SHORT, PrimitiveKind.INT, PrimitiveKind.LONG,
            PrimitiveKind.FLOAT, PrimitiveKind.DOUBLE ->
                if (element is JsonPrimitive && element.isString) throw ProtocolException("bad_request", "Malformed message")
            StructureKind.CLASS -> if (element is JsonObject) {
                for ((name, value) in element) {
                    val index = descriptor.getElementIndex(name)
                    if (index >= 0) rejectQuotedNumbers(descriptor.getElementDescriptor(index), value)
                }
            }
            StructureKind.LIST -> if (element is JsonArray && descriptor.elementsCount > 0) {
                for (item in element) rejectQuotedNumbers(descriptor.getElementDescriptor(0), item)
            }
            else -> Unit
        }
    }

    fun <T> encode(serializer: KSerializer<T>, value: T): ByteArray =
        json.encodeToString(serializer, value).toByteArray(Charsets.UTF_8)
}

object Validation {
    private val appVersion = Regex("^[0-9]+\\.[0-9]+\\.[0-9]+([-+][0-9A-Za-z.-]+)?\$")

    val knownOps: Set<String> = setOf(
        "device.status", "apps.list", "apps.icon",
        "files.roots", "files.list", "files.search", "files.thumbnail",
        "files.mkdir", "files.rename", "files.delete", "files.copy", "files.move",
        "files.read", "files.write", "files.finish", "files.abort",
        "session.info", "session.end",
    )

    fun hello(h: Hello): Hello {
        if (h.protocol != Protocol.VERSION) throw ProtocolException("bad_request", "Unsupported protocol version")
        if (h.role != "windows") throw ProtocolException("bad_request", "Unsupported role")
        if (h.name.isEmpty() || h.name.length > 64 || h.name.any { it.code < 0x20 || it.code == 0x7F }) {
            throw ProtocolException("bad_request", "Invalid computer name")
        }
        if (!appVersion.matches(h.appVersion)) throw ProtocolException("bad_request", "Invalid app version")
        if (h.mode != "session" && h.mode != "pair") throw ProtocolException("bad_request", "Invalid mode")
        return h
    }

    fun request(r: RpcRequest): RpcRequest {
        if (r.id < 1) throw ProtocolException("bad_request", "Invalid request id")
        if (r.op !in knownOps) throw ProtocolException("unsupported_op", "Unknown operation")
        return r
    }
}
