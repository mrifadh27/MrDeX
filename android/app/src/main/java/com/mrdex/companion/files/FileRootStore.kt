package com.mrdex.companion.files

import android.content.Context
import androidx.core.content.edit
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.serialization.Serializable
import kotlinx.serialization.builtins.ListSerializer
import kotlinx.serialization.json.Json
import java.util.UUID

/** A folder the owner granted through the system folder picker (Storage Access Framework). */
@Serializable
data class FileRoot(val id: String, val label: String, val treeUri: String)

class FileRootStore(context: Context) {
    private val sp = context.getSharedPreferences("mrdex_roots", Context.MODE_PRIVATE)
    private val serializer = ListSerializer(FileRoot.serializer())

    private val _roots = MutableStateFlow(load())
    val roots: StateFlow<List<FileRoot>> = _roots.asStateFlow()

    private fun load(): List<FileRoot> = try {
        Json.decodeFromString(serializer, sp.getString("roots", "[]") ?: "[]")
    } catch (e: Exception) {
        emptyList()
    }

    @Synchronized
    fun add(label: String, treeUri: String): FileRoot {
        _roots.value.firstOrNull { it.treeUri == treeUri }?.let { return it }
        val root = FileRoot("saf-" + UUID.randomUUID().toString().take(8), label.take(60), treeUri)
        save(_roots.value + root)
        return root
    }

    @Synchronized
    fun remove(id: String) {
        save(_roots.value.filter { it.id != id })
    }

    fun find(id: String): FileRoot? = _roots.value.firstOrNull { it.id == id }

    private fun save(list: List<FileRoot>) {
        sp.edit { putString("roots", Json.encodeToString(serializer, list)) }
        _roots.value = list
    }
}
