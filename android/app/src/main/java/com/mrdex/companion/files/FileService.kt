package com.mrdex.companion.files

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Point
import android.net.Uri
import android.os.SystemClock
import android.provider.DocumentsContract
import android.util.Base64
import com.mrdex.companion.protocol.PathRules
import com.mrdex.companion.protocol.RpcException
import com.mrdex.companion.protocol.jsonOf
import com.mrdex.companion.protocol.optBool
import com.mrdex.companion.protocol.optLong
import com.mrdex.companion.protocol.optString
import com.mrdex.companion.protocol.reqLong
import com.mrdex.companion.protocol.reqString
import com.mrdex.companion.server.RequestContext
import com.mrdex.companion.settings.Prefs
import kotlinx.serialization.json.JsonObject
import java.io.ByteArrayOutputStream
import java.io.FileNotFoundException
import java.io.IOException
import java.io.InputStream
import java.security.MessageDigest

/**
 * Implements the files.* operations. Everything is confined to folders the owner granted (SAF trees) or,
 * read-only, to the media collections the owner enabled. Writes and deletes are additionally gated by the
 * owner's privacy switches.
 */
class FileService(
    private val appContext: Context,
    private val roots: FileRootStore,
    private val media: MediaStoreFiles,
    private val prefs: Prefs,
) {
    private val resolver get() = appContext.contentResolver

    private class SafTarget(val tree: SafTree, val root: FileRoot)

    fun handle(ctx: RequestContext, op: String, args: JsonObject): JsonObject = when (op) {
        "files.roots" -> listRoots()
        "files.list" -> list(args)
        "files.search" -> search(args)
        "files.thumbnail" -> thumbnail(args)
        "files.mkdir" -> mkdir(args)
        "files.rename" -> rename(args)
        "files.delete" -> delete(args)
        "files.copy" -> copyOrMove(args, move = false)
        "files.move" -> copyOrMove(args, move = true)
        "files.read" -> startRead(ctx, args)
        "files.write" -> startWrite(ctx, args)
        "files.finish" -> ctx.transfers.finishUpload(args.reqLong("transferId"), args.reqString("sha256", 64))
        "files.abort" -> {
            ctx.transfers.abort(args.reqLong("transferId"))
            jsonOf()
        }
        else -> throw RpcException("unsupported_op", "Unknown operation")
    }

    // ------------------------------------------------------------------ roots

    private fun hasWritePermission(root: FileRoot): Boolean =
        resolver.persistedUriPermissions.any { it.uri == Uri.parse(root.treeUri) && it.isWritePermission }

    private fun listRoots(): JsonObject {
        val changes = prefs.state.value.allowChanges
        val saf = roots.roots.value.map {
            jsonOf("id" to it.id, "label" to it.label, "kind" to "saf", "writable" to (changes && hasWritePermission(it)))
        }
        val mediaRoots = MediaStoreFiles.Kind.entries.filter { media.hasAccess(it) }.map {
            jsonOf("id" to it.rootId, "label" to it.label, "kind" to "media", "writable" to false)
        }
        return jsonOf("roots" to (saf + mediaRoots))
    }

    private fun saf(rootId: String, needWrite: Boolean = false): SafTarget {
        if (media.kindFor(rootId) != null) {
            throw RpcException("permission_denied", "Photos, Videos and Music are read-only")
        }
        val root = roots.find(rootId) ?: throw RpcException("not_found", "Unknown folder")
        val uri = Uri.parse(root.treeUri)
        val held = resolver.persistedUriPermissions.firstOrNull { it.uri == uri }
        if (held == null || !held.isReadPermission) {
            throw RpcException("permission_denied", "Access to this folder was removed on the phone")
        }
        if (needWrite) {
            requireChanges()
            if (!held.isWritePermission) throw RpcException("permission_denied", "This folder was shared read-only")
        }
        return SafTarget(SafTree(resolver, uri), root)
    }

    private fun requireChanges() {
        if (!prefs.state.value.allowChanges) {
            throw RpcException("permission_denied", "Changing files from the computer is turned off in MrDeX Privacy settings")
        }
    }

    private fun requireDelete() {
        requireChanges()
        if (!prefs.state.value.allowDelete) {
            throw RpcException("permission_denied", "Deleting files from the computer is turned off in MrDeX Privacy settings")
        }
    }

    private fun entry(doc: SafTree.Doc, path: String? = null): JsonObject = jsonOf(
        "name" to doc.name,
        "path" to path,
        "isDir" to doc.isDir,
        "size" to (if (doc.isDir) 0L else doc.size.coerceAtLeast(0L)),
        "modifiedMs" to doc.modifiedMs,
        "mime" to doc.mime,
    )

    // ------------------------------------------------------------------ browse

    private fun list(args: JsonObject): JsonObject {
        val rootId = args.reqString("rootId", 128)
        val path = args.optString("path") ?: ""
        val offset = args.optLong("offset", 0).coerceAtLeast(0).toInt()
        val limit = args.optLong("limit", 500).coerceIn(1, 1000).toInt()

        media.kindFor(rootId)?.let { return listMedia(it, path, offset, limit) }

        val target = saf(rootId)
        val dir = target.tree.resolve(PathRules.splitRelative(path)) ?: throw RpcException("not_found", "Folder not found")
        if (!dir.isDir) throw RpcException("bad_request", "That path is not a folder")
        val visible = target.tree.children(dir.docId).filter { PathRules.isValidSegment(it.name) }
        val sorted = visible.sortedWith(compareBy<SafTree.Doc>({ !it.isDir }, { it.name.lowercase() }))
        val page = sorted.drop(offset).take(limit)
        return jsonOf(
            "entries" to page.map { entry(it) },
            "total" to sorted.size,
            "hasMore" to (offset + page.size < sorted.size),
        )
    }

    private fun listMedia(kind: MediaStoreFiles.Kind, path: String, offset: Int, limit: Int): JsonObject {
        if (!media.hasAccess(kind)) throw RpcException("permission_denied", "Allow ${kind.label} access in the MrDeX app first")
        if (path.isNotEmpty()) throw RpcException("not_found", "Media collections are flat; use the entry's path to open a file")
        val entries = media.list(kind, offset, limit + 1)
        val page = entries.take(limit).map {
            jsonOf("name" to it.name, "path" to it.id.toString(), "isDir" to false, "size" to it.size.coerceAtLeast(0L), "modifiedMs" to it.modifiedMs, "mime" to it.mime)
        }
        return jsonOf("entries" to page, "hasMore" to (entries.size > limit))
    }

    private fun search(args: JsonObject): JsonObject {
        val rootId = args.reqString("rootId", 128)
        val path = args.optString("path") ?: ""
        val query = args.reqString("query", 100).trim()
        if (query.isEmpty()) throw RpcException("bad_request", "Empty search")
        val limit = args.optLong("limit", 200).coerceIn(1, 500).toInt()
        val target = saf(rootId)
        val start = target.tree.resolve(PathRules.splitRelative(path)) ?: throw RpcException("not_found", "Folder not found")
        if (!start.isDir) throw RpcException("bad_request", "That path is not a folder")

        val deadline = SystemClock.elapsedRealtime() + 8_000
        val results = ArrayList<JsonObject>()
        val queue = ArrayDeque<Triple<SafTree.Doc, String, Int>>()
        queue.addLast(Triple(start, path, 0))
        while (queue.isNotEmpty() && results.size < limit && SystemClock.elapsedRealtime() < deadline) {
            val (dir, relPath, depth) = queue.removeFirst()
            for (child in target.tree.children(dir.docId)) {
                if (!PathRules.isValidSegment(child.name)) continue
                val childPath = if (relPath.isEmpty()) child.name else "$relPath/${child.name}"
                if (child.name.contains(query, ignoreCase = true)) results.add(entry(child, childPath))
                if (child.isDir && depth < 6) queue.addLast(Triple(child, childPath, depth + 1))
                if (results.size >= limit) break
            }
        }
        return jsonOf("entries" to results, "truncated" to (queue.isNotEmpty() || results.size >= limit))
    }

    private fun thumbnail(args: JsonObject): JsonObject {
        val rootId = args.reqString("rootId", 128)
        val path = args.reqString("path")
        val size = args.optLong("sizePx", 160).coerceIn(48, 512).toInt()
        val bitmap: Bitmap? = media.kindFor(rootId)?.let { kind ->
            if (!media.hasAccess(kind)) throw RpcException("permission_denied", "Media access is off")
            val id = path.toLongOrNull() ?: throw RpcException("bad_request", "Invalid media id")
            media.thumbnail(kind, id, size)
        } ?: run {
            if (media.kindFor(rootId) != null) null else safThumbnail(rootId, path, size)
        }
        if (bitmap == null) throw RpcException("not_found", "No preview available")
        val bytes = ByteArrayOutputStream().also { bitmap.compress(Bitmap.CompressFormat.JPEG, 75, it) }.toByteArray()
        return jsonOf("jpegBase64" to Base64.encodeToString(bytes, Base64.NO_WRAP), "width" to bitmap.width, "height" to bitmap.height)
    }

    private fun safThumbnail(rootId: String, path: String, size: Int): Bitmap? {
        val target = saf(rootId)
        val doc = target.tree.resolve(PathRules.splitRelative(path)) ?: throw RpcException("not_found", "File not found")
        if (doc.isDir) return null
        val uri = target.tree.docUri(doc.docId)
        try {
            DocumentsContract.getDocumentThumbnail(resolver, uri, Point(size, size), null)?.let { return it }
        } catch (e: Exception) {
            // fall through to a bounded decode
        }
        if (!doc.mime.startsWith("image/") || doc.size > MAX_DECODE_BYTES) return null
        return try {
            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            resolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, bounds) }
            var sample = 1
            while (bounds.outWidth / (sample * 2) >= size && bounds.outHeight / (sample * 2) >= size) sample *= 2
            val options = BitmapFactory.Options().apply { inSampleSize = sample }
            resolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, options) }
        } catch (e: Exception) {
            null
        }
    }

    // ------------------------------------------------------------------ changes

    private fun mkdir(args: JsonObject): JsonObject {
        val segments = PathRules.splitRelative(args.reqString("path"))
        if (segments.isEmpty()) throw RpcException("bad_request", "A folder name is required")
        val target = saf(args.reqString("rootId", 128), needWrite = true)
        val parent = target.tree.resolve(segments.dropLast(1)) ?: throw RpcException("not_found", "Parent folder not found")
        if (!parent.isDir) throw RpcException("bad_request", "Parent is not a folder")
        if (target.tree.children(parent.docId).any { it.name == segments.last() }) throw RpcException("exists", "Already exists")
        target.tree.createDir(parent.docId, segments.last()) ?: throw RpcException("io_error", "Could not create the folder")
        return jsonOf()
    }

    private fun rename(args: JsonObject): JsonObject {
        val segments = PathRules.splitRelative(args.reqString("path"))
        if (segments.isEmpty()) throw RpcException("bad_request", "Cannot rename the root")
        val newName = args.reqString("newName", 255)
        PathRules.validateSegment(newName)
        val target = saf(args.reqString("rootId", 128), needWrite = true)
        val doc = target.tree.resolve(segments) ?: throw RpcException("not_found", "Not found")
        val parent = target.tree.resolve(segments.dropLast(1)) ?: throw RpcException("not_found", "Not found")
        if (target.tree.children(parent.docId).any { it.name == newName }) throw RpcException("exists", "Already exists")
        target.tree.rename(doc.docId, newName) ?: throw RpcException("io_error", "The provider refused the rename")
        return jsonOf()
    }

    private fun delete(args: JsonObject): JsonObject {
        val segments = PathRules.splitRelative(args.reqString("path"))
        if (segments.isEmpty()) throw RpcException("bad_request", "Cannot delete the root")
        requireDelete()
        val target = saf(args.reqString("rootId", 128), needWrite = true)
        val doc = target.tree.resolve(segments) ?: throw RpcException("not_found", "Not found")
        if (!target.tree.delete(doc.docId)) throw RpcException("io_error", "Could not delete")
        return jsonOf()
    }

    private fun copyOrMove(args: JsonObject, move: Boolean): JsonObject {
        val srcSegments = PathRules.splitRelative(args.reqString("path"))
        val dstSegments = PathRules.splitRelative(args.reqString("destPath"))
        if (srcSegments.isEmpty() || dstSegments.isEmpty()) throw RpcException("bad_request", "Source and destination paths are required")
        if (move) requireDelete() // a move removes the source
        val src = saf(args.reqString("rootId", 128))
        val dst = saf(args.reqString("destRootId", 128), needWrite = true)
        val doc = src.tree.resolve(srcSegments) ?: throw RpcException("not_found", "Source not found")
        val dstParent = dst.tree.resolve(dstSegments.dropLast(1)) ?: throw RpcException("not_found", "Destination folder not found")
        if (!dstParent.isDir) throw RpcException("bad_request", "Destination is not a folder")
        val name = dstSegments.last()
        if (dst.tree.children(dstParent.docId).any { it.name == name }) throw RpcException("exists", "Destination already exists")
        if (src.root.id == dst.root.id && doc.isDir && dstSegments.take(srcSegments.size) == srcSegments) {
            throw RpcException("bad_request", "Cannot copy a folder into itself")
        }
        try {
            copyTree(src.tree, doc, dst.tree, dstParent.docId, name, 0, IntArray(1))
        } catch (e: IOException) {
            throw RpcException(if (e.message?.contains("ENOSPC") == true) "no_space" else "io_error", "Copy failed")
        }
        if (move && !src.tree.delete(doc.docId)) throw RpcException("io_error", "Copied, but the source could not be removed")
        return jsonOf()
    }

    private fun copyTree(src: SafTree, doc: SafTree.Doc, dst: SafTree, dstParentId: String, name: String, depth: Int, count: IntArray) {
        if (depth > 20) throw RpcException("too_large", "Folder nesting is too deep")
        if (++count[0] > 20_000) throw RpcException("too_large", "Too many items to copy at once")
        if (doc.isDir) {
            val newDir = dst.createDir(dstParentId, name) ?: throw IOException("Could not create folder")
            for (child in src.children(doc.docId)) {
                if (!PathRules.isValidSegment(child.name)) continue
                copyTree(src, child, dst, newDir, child.name, depth + 1, count)
            }
        } else {
            val newFile = dst.createFile(dstParentId, name) ?: throw IOException("Could not create file")
            src.openInput(doc.docId).use { input -> dst.openOutput(newFile, "w").use { output -> input.copyTo(output) } }
        }
    }

    // ------------------------------------------------------------------ transfers

    private fun startRead(ctx: RequestContext, args: JsonObject): JsonObject {
        val rootId = args.reqString("rootId", 128)
        val path = args.reqString("path")
        val offset = args.optLong("offset", 0)
        if (offset < 0) throw RpcException("bad_request", "Invalid offset")

        val opener: () -> InputStream
        val size: Long
        val modified: Long
        val kind = media.kindFor(rootId)
        if (kind != null) {
            if (!media.hasAccess(kind)) throw RpcException("permission_denied", "Allow ${kind.label} access in the MrDeX app first")
            val id = path.toLongOrNull() ?: throw RpcException("bad_request", "Invalid media id")
            val item = media.stat(kind, id) ?: throw RpcException("not_found", "Not found")
            size = item.size
            modified = item.modifiedMs
            opener = { resolver.openInputStream(media.uri(kind, id)) ?: throw IOException("Could not open the file") }
        } else {
            val target = saf(rootId)
            val doc = target.tree.resolve(PathRules.splitRelative(path)) ?: throw RpcException("not_found", "Not found")
            if (doc.isDir) throw RpcException("bad_request", "That path is a folder")
            size = doc.size
            modified = doc.modifiedMs
            opener = { target.tree.openInput(doc.docId) }
        }
        if (size >= 0 && offset > size) throw RpcException("bad_request", "Offset is beyond the end of the file")

        ctx.transfers.requireCapacity()
        val id = ctx.transfers.newId()
        val job = DownloadJob(id, opener, size, offset, ctx.writer, ctx.session)
        // Data frames must not reach the computer before the response that tells it the transfer id.
        ctx.afterReply = { ctx.transfers.startDownload(job) }
        return jsonOf("transferId" to id, "size" to size, "modifiedMs" to modified)
    }

    private fun startWrite(ctx: RequestContext, args: JsonObject): JsonObject {
        val segments = PathRules.splitRelative(args.reqString("path"))
        if (segments.isEmpty()) throw RpcException("bad_request", "A file name is required")
        val size = args.reqLong("size")
        if (size < 0) throw RpcException("bad_request", "Invalid size")
        val policy = args.optString("policy", 16) ?: "fail"
        if (policy !in setOf("fail", "rename", "replace")) throw RpcException("bad_request", "Invalid conflict policy")
        val resume = args.optBool("resume", false)

        val target = saf(args.reqString("rootId", 128), needWrite = true)
        val tree = target.tree
        val parent = tree.resolve(segments.dropLast(1)) ?: throw RpcException("not_found", "Folder not found")
        if (!parent.isDir) throw RpcException("bad_request", "Destination is not a folder")

        val siblings = tree.children(parent.docId)
        val requested = segments.last()
        val existing = siblings.firstOrNull { it.name == requested }
        var finalName = requested
        var replaceId: String? = null
        if (existing != null) {
            when (policy) {
                "fail" -> throw RpcException("exists", "A file with that name already exists")
                "replace" -> {
                    if (existing.isDir) throw RpcException("bad_request", "A folder has that name")
                    replaceId = existing.docId
                }
                else -> finalName = uniqueName(requested, siblings.map { it.name }.toSet())
            }
        }

        val partialName = "$finalName.mrdexpart"
        if (!PathRules.isValidSegment(partialName)) throw RpcException("bad_request", "File name is too long")
        val existingPartial = siblings.firstOrNull { it.name == partialName && !it.isDir }
        val digest = MessageDigest.getInstance("SHA-256")
        var offset = 0L

        // Resume: re-hash the bytes already on the phone so the final checksum covers the whole file.
        if (existingPartial != null && resume && existingPartial.size in 1..size) {
            try {
                tree.openInput(existingPartial.docId).use { input ->
                    val buffer = ByteArray(64 * 1024)
                    var remaining = existingPartial.size
                    while (remaining > 0) {
                        val n = input.read(buffer, 0, minOf(buffer.size.toLong(), remaining).toInt())
                        if (n < 0) throw IOException("short partial file")
                        digest.update(buffer, 0, n)
                        remaining -= n
                    }
                }
                offset = existingPartial.size
            } catch (e: IOException) {
                digest.reset()
                offset = 0L
            }
        }
        if (existingPartial != null && offset == 0L) tree.delete(existingPartial.docId)

        val partialId: String = if (existingPartial != null && offset > 0L) {
            existingPartial.docId
        } else {
            tree.createFile(parent.docId, partialName) ?: throw RpcException("io_error", "Could not create the file")
        }

        var out: java.io.OutputStream? = null
        if (offset > 0L) {
            out = try {
                tree.openOutput(partialId, "wa")
            } catch (e: Exception) {
                null // this provider cannot append: restart from zero below
            }
        }
        if (out == null) {
            digest.reset()
            offset = 0L
            out = try {
                tree.openOutput(partialId, "w")
            } catch (e: IOException) {
                throw RpcException("io_error", "Could not open the file for writing")
            }
        }

        val id = ctx.transfers.newId()
        ctx.transfers.addUpload(UploadJob(id, tree, partialId, finalName, replaceId, size, offset, digest, out))
        return jsonOf("transferId" to id, "offset" to offset, "name" to finalName)
    }

    /** "photo.jpg" -> "photo (1).jpg", "photo (2).jpg", ... */
    private fun uniqueName(name: String, taken: Set<String>): String {
        val dot = name.lastIndexOf('.')
        val stem = if (dot > 0) name.substring(0, dot) else name
        val ext = if (dot > 0) name.substring(dot) else ""
        var n = 1
        while (true) {
            val candidate = "$stem ($n)$ext"
            if (candidate !in taken && "$candidate.mrdexpart" !in taken) return candidate
            n++
        }
    }

    private companion object {
        const val MAX_DECODE_BYTES = 30L * 1024 * 1024
    }
}
