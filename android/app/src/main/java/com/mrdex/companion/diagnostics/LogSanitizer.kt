package com.mrdex.companion.diagnostics

/** Applied to every diagnostic line before it is stored or shown, so logs are safe to share. */
object LogSanitizer {
    private val ipv4 = Regex("\\b(\\d{1,3})\\.(\\d{1,3})\\.(\\d{1,3})\\.\\d{1,3}\\b")
    private val longHex = Regex("\\b[0-9a-fA-F]{16,}\\b")
    private val control = Regex("[\\u0000-\\u001F\\u007F]")

    fun sanitize(line: String): String {
        var out = ipv4.replace(line) { "${it.groupValues[1]}.${it.groupValues[2]}.${it.groupValues[3]}.x" }
        out = longHex.replace(out) { it.value.take(8) + "..." }
        out = control.replace(out, " ")
        return if (out.length > 500) out.take(500) + "..." else out
    }
}
