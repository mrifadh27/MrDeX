package com.mrdex.companion.files

import android.Manifest
import android.content.ContentResolver
import android.content.ContentUris
import android.content.Context
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.MediaStore
import android.util.Size
import androidx.core.content.ContextCompat

/**
 * Read-only access to the Photos, Videos and Music collections through MediaStore. Available only after
 * the owner grants the matching media permission in the File access screen.
 */
class MediaStoreFiles(private val context: Context) {
    enum class Kind(val rootId: String, val label: String, val collection: Uri) {
        IMAGES("media:images", "Photos", MediaStore.Images.Media.EXTERNAL_CONTENT_URI),
        VIDEO("media:video", "Videos", MediaStore.Video.Media.EXTERNAL_CONTENT_URI),
        AUDIO("media:audio", "Music", MediaStore.Audio.Media.EXTERNAL_CONTENT_URI),
    }

    class Entry(val id: Long, val name: String, val size: Long, val modifiedMs: Long, val mime: String)

    fun kindFor(rootId: String): Kind? = Kind.entries.firstOrNull { it.rootId == rootId }

    private fun granted(permission: String) =
        ContextCompat.checkSelfPermission(context, permission) == PackageManager.PERMISSION_GRANTED

    fun hasAccess(kind: Kind): Boolean {
        if (Build.VERSION.SDK_INT >= 33) {
            val permission = when (kind) {
                Kind.IMAGES -> Manifest.permission.READ_MEDIA_IMAGES
                Kind.VIDEO -> Manifest.permission.READ_MEDIA_VIDEO
                Kind.AUDIO -> Manifest.permission.READ_MEDIA_AUDIO
            }
            if (granted(permission)) return true
            // Android 14 "selected photos and videos" access.
            return Build.VERSION.SDK_INT >= 34 && kind != Kind.AUDIO &&
                granted(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED)
        }
        return granted(Manifest.permission.READ_EXTERNAL_STORAGE)
    }

    fun uri(kind: Kind, id: Long): Uri = ContentUris.withAppendedId(kind.collection, id)

    private val projection = arrayOf(
        MediaStore.MediaColumns._ID,
        MediaStore.MediaColumns.DISPLAY_NAME,
        MediaStore.MediaColumns.SIZE,
        MediaStore.MediaColumns.DATE_MODIFIED,
        MediaStore.MediaColumns.MIME_TYPE,
    )

    /** Newest first. */
    fun list(kind: Kind, offset: Int, limit: Int): List<Entry> {
        val extras = Bundle().apply {
            putInt(ContentResolver.QUERY_ARG_LIMIT, limit)
            putInt(ContentResolver.QUERY_ARG_OFFSET, offset)
            putStringArray(ContentResolver.QUERY_ARG_SORT_COLUMNS, arrayOf(MediaStore.MediaColumns.DATE_MODIFIED))
            putInt(ContentResolver.QUERY_ARG_SORT_DIRECTION, ContentResolver.QUERY_SORT_DIRECTION_DESCENDING)
        }
        val out = ArrayList<Entry>()
        context.contentResolver.query(kind.collection, projection, extras, null)?.use { c ->
            while (c.moveToNext()) out.add(readEntry(c))
        }
        return out
    }

    fun stat(kind: Kind, id: Long): Entry? {
        context.contentResolver.query(uri(kind, id), projection, null, null, null)?.use { c ->
            if (c.moveToFirst()) return readEntry(c)
        }
        return null
    }

    private fun readEntry(c: android.database.Cursor) = Entry(
        id = c.getLong(0),
        name = displayName(c.getString(1) ?: "unnamed"),
        size = if (c.isNull(2)) -1L else c.getLong(2),
        modifiedMs = c.getLong(3) * 1000L,
        mime = c.getString(4) ?: "application/octet-stream",
    )

    /** Names are shown to the computer's user; strip characters that could spoof a file name. */
    private fun displayName(raw: String): String {
        val cleaned = buildString {
            for (ch in raw) {
                val c = ch.code
                append(if (c < 0x20 || c == 0x7F || c in 0x202A..0x202E || c in 0x2066..0x2069 || ch == '/' || ch == '\\') '_' else ch)
            }
        }
        return cleaned.take(255).ifEmpty { "unnamed" }
    }

    fun thumbnail(kind: Kind, id: Long, sizePx: Int): Bitmap? = try {
        context.contentResolver.loadThumbnail(uri(kind, id), Size(sizePx, sizePx), null)
    } catch (e: Exception) {
        null
    }
}
