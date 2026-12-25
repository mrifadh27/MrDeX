package com.mrdex.companion.protocol

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.longOrNull

/** An operation-level failure that is reported to the computer as an error response, not a dropped link. */
class RpcException(val code: String, message: String) : Exception(message)

fun JsonObject.reqString(key: String, maxLen: Int = 4096): String {
    val p = this[key] as? JsonPrimitive
    if (p == null || !p.isString) throw RpcException("bad_request", "Missing or invalid '$key'")
    val s = p.content
    if (s.length > maxLen) throw RpcException("bad_request", "'$key' is too long")
    return s
}

fun JsonObject.optString(key: String, maxLen: Int = 4096): String? =
    if (containsKey(key)) reqString(key, maxLen) else null

fun JsonObject.reqLong(key: String): Long {
    val p = this[key] as? JsonPrimitive
    val v = if (p != null && !p.isString) p.longOrNull else null
    return v ?: throw RpcException("bad_request", "Missing or invalid '$key'")
}

fun JsonObject.optLong(key: String, default: Long): Long = if (containsKey(key)) reqLong(key) else default

fun JsonObject.optBool(key: String, default: Boolean): Boolean {
    if (!containsKey(key)) return default
    val p = this[key] as? JsonPrimitive
    val v = if (p != null && !p.isString) p.booleanOrNull else null
    return v ?: throw RpcException("bad_request", "Invalid '$key'")
}
