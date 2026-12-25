package com.mrdex.companion.protocol

import java.io.InputStream
import java.io.OutputStream
import java.nio.ByteBuffer

/** Constants from shared/protocol/PROTOCOL.md. Keep in sync with gen_vectors.py. */
object Protocol {
    const val VERSION = 1
    const val MAGIC = 0x4D58
    const val HEADER_SIZE = 18
    const val MAX_PAYLOAD = 1_048_576
    const val DEFAULT_PORT = 47653
    const val DATA_PREFIX_SIZE = 12
    const val DATA_CHUNK_SIZE = 262_144
}

enum class FrameType(val code: Int) {
    HELLO(1), HELLO_OK(2), PAIR(3), REQUEST(4), RESPONSE(5), DATA(6), EVENT(7), PING(8), PONG(9), BYE(10), ERROR(11);

    companion object {
        private val byCode: Map<Int, FrameType> = entries.associateBy { it.code }
        fun fromCode(code: Int): FrameType? = byCode[code]
    }
}

/** [code] is one of the stable lowercase identifiers in PROTOCOL.md (e.g. "bad_magic", "bad_request"). */
class ProtocolException(val code: String, message: String = code) : Exception(message)

class Frame(val type: FrameType, val seq: Long, val payload: ByteArray)

class FrameHeader(val type: FrameType, val length: Int, val seq: Long)

object FrameCodec {
    fun encode(type: FrameType, seq: Long, payload: ByteArray): ByteArray {
        require(payload.size <= Protocol.MAX_PAYLOAD) { "payload too large" }
        val buf = ByteBuffer.allocate(Protocol.HEADER_SIZE + payload.size) // big-endian by default
        buf.putShort(Protocol.MAGIC.toShort())
        buf.put(Protocol.VERSION.toByte())
        buf.put(type.code.toByte())
        buf.putShort(0)
        buf.putInt(payload.size)
        buf.putLong(seq)
        buf.put(payload)
        return buf.array()
    }

    /** Validation order is normative: magic, version, type, flags, length, seq. */
    fun parseHeader(header: ByteArray, expectedSeq: Long): FrameHeader {
        if (header.size < Protocol.HEADER_SIZE) throw ProtocolException("truncated")
        val buf = ByteBuffer.wrap(header)
        val magic = buf.short.toInt() and 0xFFFF
        val version = buf.get().toInt() and 0xFF
        val typeCode = buf.get().toInt() and 0xFF
        val flags = buf.short.toInt() and 0xFFFF
        val length = buf.int.toLong() and 0xFFFFFFFFL
        val seq = buf.long
        if (magic != Protocol.MAGIC) throw ProtocolException("bad_magic")
        if (version != Protocol.VERSION) throw ProtocolException("bad_version")
        val type = FrameType.fromCode(typeCode) ?: throw ProtocolException("bad_type")
        if (flags != 0) throw ProtocolException("bad_flags")
        if (length > Protocol.MAX_PAYLOAD) throw ProtocolException("too_large")
        if (seq != expectedSeq) throw ProtocolException("bad_seq")
        return FrameHeader(type, length.toInt(), seq)
    }
}

/** Reads frames and enforces a strictly increasing sequence (replay / reorder protection). */
class FrameReader(private val input: InputStream, startSeq: Long = 1L) {
    private var expectedSeq = startSeq

    /** Returns null on a clean end of stream (no byte of a new frame was received). */
    fun read(): Frame? {
        val header = ByteArray(Protocol.HEADER_SIZE)
        val first = input.read()
        if (first < 0) return null
        header[0] = first.toByte()
        readFully(header, 1, Protocol.HEADER_SIZE - 1)
        val h = FrameCodec.parseHeader(header, expectedSeq)
        val payload = ByteArray(h.length)
        readFully(payload, 0, payload.size)
        expectedSeq++
        return Frame(h.type, h.seq, payload)
    }

    private fun readFully(buf: ByteArray, off: Int, len: Int) {
        var done = 0
        while (done < len) {
            val n = input.read(buf, off + done, len - done)
            if (n < 0) throw ProtocolException("truncated")
            done += n
        }
    }
}

/** Thread-safe: frames from the request loop and from transfer threads never interleave. */
class FrameWriter(private val out: OutputStream, startSeq: Long = 1L) {
    private var seq = startSeq

    @Synchronized
    fun write(type: FrameType, payload: ByteArray) {
        val bytes = FrameCodec.encode(type, seq, payload)
        out.write(bytes)
        out.flush()
        seq++
    }
}

/** DATA frame payload: transferId (u32) | offset (u64) | bytes. */
object DataChunk {
    class Parsed(val transferId: Long, val offset: Long, val dataStart: Int)

    fun encode(transferId: Long, offset: Long, data: ByteArray, length: Int = data.size): ByteArray {
        val buf = ByteBuffer.allocate(Protocol.DATA_PREFIX_SIZE + length)
        buf.putInt((transferId and 0xFFFFFFFFL).toInt())
        buf.putLong(offset)
        buf.put(data, 0, length)
        return buf.array()
    }

    fun parse(payload: ByteArray): Parsed {
        if (payload.size < Protocol.DATA_PREFIX_SIZE) throw ProtocolException("bad_request", "DATA frame too short")
        val buf = ByteBuffer.wrap(payload)
        val id = buf.int.toLong() and 0xFFFFFFFFL
        val offset = buf.long
        if (offset < 0) throw ProtocolException("bad_request", "Negative offset")
        return Parsed(id, offset, Protocol.DATA_PREFIX_SIZE)
    }
}
