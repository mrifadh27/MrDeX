package com.mrdex.companion.files

import android.content.ContentResolver
import android.database.Cursor
import android.net.Uri
import android.provider.DocumentsContract
import android.provider.DocumentsContract.Document
import java.io.FileNotFoundException
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream

/**
 * Thin wrapper over DocumentsContract for one granted folder tree. Paths from the computer are resolved
 * one segment at a time by display name inside the tree, so a path can never escape the granted folder.
 */
class SafTree(private val resolver: ContentResolver, val treeUri: Uri) {
    class Doc(
        val docId: String,
        val name: String,
        val mime: String,
        val size: Long,
        val modifiedMs: Long,
        val flags: Int,
    ) {
        val isDir: Boolean get() = mime == Document.MIME_TYPE_DIR
    }

    val rootDocId: String = DocumentsContract.getTreeDocumentId(treeUri)

    private val projection = arrayOf(
        Document.COLUMN_DOCUMENT_ID,
        Document.COLUMN_DISPLAY_NAME,
        Document.COLUMN_MIME_TYPE,
        Document.COLUMN_SIZE,
        Document.COLUMN_LAST_MODIFIED,
        Document.COLUMN_FLAGS,
    )

    fun docUri(docId: String): Uri = DocumentsContract.buildDocumentUriUsingTree(treeUri, docId)

    private fun readDoc(c: Cursor) = Doc(
        docId = c.getString(0),
        name = c.getString(1) ?: "",
        mime = c.getString(2) ?: "",
        size = if (c.isNull(3)) -1L else c.getLong(3),
        modifiedMs = if (c.isNull(4)) 0L else c.getLong(4),
        flags = c.getInt(5),
    )

    fun children(parentDocId: String): List<Doc> {
        val uri = DocumentsContract.buildChildDocumentsUriUsingTree(treeUri, parentDocId)
        val out = ArrayList<Doc>()
        resolver.query(uri, projection, null, null, null)?.use { c ->
            while (c.moveToNext()) out.add(readDoc(c))
        }
        return out
    }

    fun stat(docId: String): Doc? {
        resolver.query(docUri(docId), projection, null, null, null)?.use { c ->
            if (c.moveToFirst()) return readDoc(c)
        }
        return null
    }

    fun rootDoc(): Doc = stat(rootDocId) ?: throw FileNotFoundException("Folder is no longer available")

    /** Walks [segments] from the tree root; returns null if any segment is missing or is not a folder. */
    fun resolve(segments: List<String>): Doc? {
        var current = rootDoc()
        for (segment in segments) {
            if (!current.isDir) return null
            current = children(current.docId).firstOrNull { it.name == segment } ?: return null
        }
        return current
    }

    fun createDir(parentDocId: String, name: String): String? = create(parentDocId, Document.MIME_TYPE_DIR, name)

    fun createFile(parentDocId: String, name: String): String? =
        create(parentDocId, "application/octet-stream", name)

    private fun create(parentDocId: String, mime: String, name: String): String? {
        val uri = DocumentsContract.createDocument(resolver, docUri(parentDocId), mime, name) ?: return null
        return DocumentsContract.getDocumentId(uri)
    }

    /** Returns the new document id, or null if the provider refused. */
    fun rename(docId: String, newName: String): String? {
        val uri = DocumentsContract.renameDocument(resolver, docUri(docId), newName) ?: return null
        return DocumentsContract.getDocumentId(uri)
    }

    fun delete(docId: String): Boolean = try {
        DocumentsContract.deleteDocument(resolver, docUri(docId))
    } catch (e: FileNotFoundException) {
        false
    }

    fun openInput(docId: String): InputStream =
        resolver.openInputStream(docUri(docId)) ?: throw IOException("Could not open the file")

    /** [mode] is "w" (truncate) or "wa" (append; not every provider supports it). */
    fun openOutput(docId: String, mode: String): OutputStream =
        resolver.openOutputStream(docUri(docId), mode) ?: throw IOException("Could not open the file for writing")
}
