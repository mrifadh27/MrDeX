package com.mrdex.companion.protocol

/**
 * Validation for relative paths received from the computer. Paths are never joined into filesystem
 * paths on the phone: segments are looked up one by one inside a root the owner granted. These rules are
 * defense in depth, and they keep names that could spoof the UI (bidi overrides) out of both directions.
 */
object PathRules {
    private val bidi: Set<Int> = ((0x202A..0x202E) + (0x2066..0x2069)).toHashSet()
    private val packageName = Regex("^[A-Za-z][A-Za-z0-9_]*(\\.[A-Za-z][A-Za-z0-9_]*)+\$")

    private fun bad(): ProtocolException = ProtocolException("bad_request", "Invalid path")

    /** "" is the root and yields an empty list. */
    fun splitRelative(path: String): List<String> {
        if (path.isEmpty()) return emptyList()
        if (path.startsWith("/")) throw bad()
        val segments = path.split("/")
        for (segment in segments) validateSegment(segment)
        return segments
    }

    fun validateSegment(segment: String) {
        if (segment.isEmpty() || segment == "." || segment == "..") throw bad()
        if (segment.toByteArray(Charsets.UTF_8).size > 255) throw bad()
        for (ch in segment) {
            val c = ch.code
            if (ch == '\\' || c < 0x20 || c == 0x7F || c in bidi) throw bad()
        }
    }

    fun isValidSegment(segment: String): Boolean = try {
        validateSegment(segment)
        true
    } catch (e: ProtocolException) {
        false
    }

    fun isValidPackageName(name: String): Boolean = name.length <= 255 && packageName.matches(name)
}
