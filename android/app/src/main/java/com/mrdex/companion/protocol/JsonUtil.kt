package com.mrdex.companion.protocol

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive

/** Builds a JsonObject from pairs; null values are omitted. Lists become arrays. */
fun jsonOf(vararg pairs: Pair<String, Any?>): JsonObject {
    val map = LinkedHashMap<String, JsonElement>()
    for ((key, value) in pairs) {
        if (value != null) map[key] = toJson(value)
    }
    return JsonObject(map)
}

private fun toJson(value: Any?): JsonElement = when (value) {
    null -> JsonNull
    is JsonElement -> value
    is String -> JsonPrimitive(value)
    is Boolean -> JsonPrimitive(value)
    is Number -> JsonPrimitive(value)
    is List<*> -> JsonArray(value.map { toJson(it) })
    else -> JsonPrimitive(value.toString())
}

fun JsonObject.toBytes(): ByteArray =
    Wire.json.encodeToString(JsonObject.serializer(), this).toByteArray(Charsets.UTF_8)
