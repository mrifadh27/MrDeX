package com.mrdex.companion.protocol

private const val HEX_DIGITS = "0123456789abcdef"

fun ByteArray.toHex(): String {
    val sb = StringBuilder(size * 2)
    for (b in this) {
        val v = b.toInt() and 0xFF
        sb.append(HEX_DIGITS[v ushr 4]).append(HEX_DIGITS[v and 0x0F])
    }
    return sb.toString()
}

private fun hexValue(c: Char): Int = when (c) {
    in '0'..'9' -> c - '0'
    in 'a'..'f' -> c - 'a' + 10
    in 'A'..'F' -> c - 'A' + 10
    else -> -1
}

/** Strict ASCII hex decoding. Throws [IllegalArgumentException] on odd length or any non-hex character. */
fun String.hexToBytes(): ByteArray {
    require(length % 2 == 0) { "odd-length hex string" }
    val out = ByteArray(length / 2)
    for (i in out.indices) {
        val hi = hexValue(this[2 * i])
        val lo = hexValue(this[2 * i + 1])
        require(hi >= 0 && lo >= 0) { "non-hex character" }
        out[i] = ((hi shl 4) or lo).toByte()
    }
    return out
}
