package com.mrdex.companion.files

import com.mrdex.companion.protocol.DataChunk
import com.mrdex.companion.protocol.FrameType
import com.mrdex.companion.protocol.FrameWriter
import com.mrdex.companion.protocol.Protocol
import com.mrdex.companion.protocol.ProtocolException
import com.mrdex.companion.protocol.RpcException
import com.mrdex.companion.protocol.jsonOf
import com.mrdex.companion.protocol.toBytes
import com.mrdex.companion.protocol.toHex
import com.mrdex.companion.server.ActiveSession
import kotlinx.serialization.json.JsonObject
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.security.MessageDigest
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicLong

private fun transferError(id: Long, code: String, message: String): ByteArray =
    jsonOf("event" to "transfer.error", "transferId" to id, "code" to code, "message" to message).toBytes()

/** Streams one file to the computer as DATA frames, then reports the SHA-256 of the whole file. */
class DownloadJob(
    val id: Long,
    private val openStream: () -> InputStream,
    private val size: Long,
    private val startOffset: Long,
    private val writer: FrameWriter,
    private val session: ActiveSession,
) : Runnable {
    @Volatile
    var cancelled = false

    private fun sendError(code: String, message: String) {
        try {
            writer.write(FrameType.EVENT, transferError(id, code, message))
        } catch (e: IOException) {
            // connection already gone
        }
    }

    override fun run() {
        try {
            openStream().use { input ->
                val digest = MessageDigest.getInstance("SHA-256")
                val buffer = ByteArray(Protocol.DATA_CHUNK_SIZE)
                var position = 0L
                // The hash always covers the whole file, so a resumed download re-reads (but does not resend) the prefix.
                while (position < startOffset) {
                    val want = minOf(buffer.size.toLong(), startOffset - position).toInt()
                    val n = input.read(buffer, 0, want)
                    if (n < 0) throw IOException("File is shorter than the resume offset")
                    digest.update(buffer, 0, n)
                    position += n
                }
                while (!cancelled) {
                    val n = input.read(buffer)
                    if (n < 0) break
                    digest.update(buffer, 0, n)
                    writer.write(FrameType.DATA, DataChunk.encode(id, position, buffer, n))
                    position += n
                    session.bytesOut.addAndGet(n.toLong())
                }
                if (cancelled) {
                    sendError("cancelled", "Transfer cancelled")
                    return
                }
                if (size >= 0 && position != size) {
                    sendError("io_error", "The file changed while it was being read")
                    return
                }
                val end = jsonOf("event" to "transfer.end", "transferId" to id, "sha256" to digest.digest().toHex())
                writer.write(FrameType.EVENT, end.toBytes())
            }
        } catch (e: IOException) {
            sendError("io_error", "Could not read the file")
        } catch (e: RuntimeException) {
            sendError("internal", "Unexpected error while reading the file")
        }
    }
}

/** Receives one file. Data goes to "<name>.mrdexpart" and is renamed only after the checksum matches. */
class UploadJob(
    val id: Long,
    private val tree: SafTree,
    private val partialDocId: String,
    private val finalName: String,
    private val replaceDocId: String?,
    private val size: Long,
    startReceived: Long,
    private val digest: MessageDigest,
    private var out: OutputStream?,
) {
    var received: Long = startReceived
        private set

    fun onData(offset: Long, payload: ByteArray, start: Int) {
        val stream = out ?: throw RpcException("cancelled", "Transfer is closed")
        if (offset != received) throw RpcException("bad_request", "Unexpected data offset")
        val length = payload.size - start
        if (received + length > size) throw RpcException("too_large", "More data than announced")
        stream.write(payload, start, length)
        digest.update(payload, start, length)
        received += length
    }

    fun finish(clientSha256: String): JsonObject {
        val stream = out ?: throw RpcException("cancelled", "Transfer is closed")
        stream.flush()
        stream.close()
        out = null
        // An incomplete upload keeps its partial file so the computer can resume it.
        if (received != size) throw RpcException("io_error", "Upload is incomplete")
        val actual = digest.digest().toHex()
        if (!actual.equals(clientSha256, ignoreCase = true)) {
            tree.delete(partialDocId)
            throw RpcException("hash_mismatch", "Checksum mismatch; the partial file was removed")
        }
        if (replaceDocId != null) tree.delete(replaceDocId)
        tree.rename(partialDocId, finalName) ?: throw RpcException("io_error", "Could not finalize the file name")
        return jsonOf("name" to finalName, "size" to size, "sha256" to actual)
    }

    fun abort(deletePartial: Boolean) {
        try {
            out?.close()
        } catch (e: IOException) {
            // ignore
        }
        out = null
        if (deletePartial) tree.delete(partialDocId)
    }
}

/** Per-connection transfer bookkeeping. */
class TransferTable(private val session: ActiveSession, private val writer: FrameWriter) {
    private val nextId = AtomicLong(1)
    private val uploads = ConcurrentHashMap<Long, UploadJob>()
    private val downloads = ConcurrentHashMap<Long, DownloadJob>()

    fun newId(): Long = nextId.getAndIncrement()

    /** Throws before any reply is written, so the computer is never told a transfer started when it did not. */
    fun requireCapacity() {
        if (uploads.size + downloads.size >= MAX_CONCURRENT) {
            throw RpcException("rate_limited", "Too many transfers at once")
        }
    }

    fun addUpload(job: UploadJob) {
        requireCapacity()
        uploads[job.id] = job
    }

    /** Capacity was already checked by [requireCapacity] while the request was handled. */
    fun startDownload(job: DownloadJob) {
        downloads[job.id] = job
        Thread({
            try {
                job.run()
            } finally {
                downloads.remove(job.id)
            }
        }, "mrdex-download-${job.id}").apply { isDaemon = true }.start()
    }

    /** Called from the connection's read loop for every DATA frame. */
    fun onData(payload: ByteArray) {
        val chunk = DataChunk.parse(payload)
        val job = uploads[chunk.transferId] ?: throw ProtocolException("bad_request", "Unknown transfer")
        try {
            job.onData(chunk.offset, payload, chunk.dataStart)
        } catch (e: RpcException) {
            uploads.remove(job.id)
            job.abort(deletePartial = false)
            writer.write(FrameType.EVENT, transferError(job.id, e.code, e.message ?: "Upload failed"))
        } catch (e: IOException) {
            uploads.remove(job.id)
            job.abort(deletePartial = false)
            val full = e.message?.contains("ENOSPC", true) == true || e.message?.contains("No space", true) == true
            writer.write(
                FrameType.EVENT,
                transferError(job.id, if (full) "no_space" else "io_error", if (full) "The phone's storage is full" else "Could not write the file"),
            )
        }
    }

    fun finishUpload(id: Long, sha256: String): JsonObject {
        val job = uploads.remove(id) ?: throw RpcException("not_found", "Unknown transfer")
        return job.finish(sha256)
    }

    fun abort(id: Long) {
        downloads[id]?.cancelled = true
        uploads.remove(id)?.abort(deletePartial = false)
    }

    fun cancelAll() {
        downloads.values.forEach { it.cancelled = true }
        uploads.values.forEach { it.abort(deletePartial = false) }
        uploads.clear()
    }

    private companion object {
        const val MAX_CONCURRENT = 4
    }
}
