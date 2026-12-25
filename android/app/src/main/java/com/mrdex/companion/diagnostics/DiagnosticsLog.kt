package com.mrdex.companion.diagnostics

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.time.LocalTime
import java.time.format.DateTimeFormatter

/**
 * In-memory ring buffer of sanitized diagnostic lines. It never records file names, file contents,
 * clipboard data or keystrokes, and it is cleared when the process ends.
 */
class DiagnosticsLog(private val capacity: Int = 300) {
    private val formatter = DateTimeFormatter.ofPattern("HH:mm:ss")
    private val _lines = MutableStateFlow<List<String>>(emptyList())
    val lines: StateFlow<List<String>> = _lines.asStateFlow()

    fun i(message: String) = add("I", message)
    fun w(message: String) = add("W", message)
    fun e(message: String) = add("E", message)

    @Synchronized
    private fun add(level: String, message: String) {
        val line = "${LocalTime.now().format(formatter)} $level ${LogSanitizer.sanitize(message)}"
        val current = _lines.value
        val trimmed = if (current.size >= capacity) current.drop(current.size - capacity + 1) else current
        _lines.value = trimmed + line
    }

    fun asText(): String = _lines.value.joinToString("\n")
}
