package com.mrdex.companion.protocol

import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.int
import kotlinx.serialization.json.long
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream

/** Checks the Kotlin implementation byte-for-byte against the shared vectors produced by the Python reference. */
class ProtocolVectorsTest {

    @Test
    fun constantsMatchTheVectors() {
        val c = TestVectors.obj("constants")
        assertEquals(c.getValue("magic").jsonPrimitive.int, Protocol.MAGIC)
        assertEquals(c.getValue("headerSize").jsonPrimitive.int, Protocol.HEADER_SIZE)
        assertEquals(c.getValue("maxPayload").jsonPrimitive.int, Protocol.MAX_PAYLOAD)
        assertEquals(c.getValue("defaultPort").jsonPrimitive.int, Protocol.DEFAULT_PORT)
        val types = c.getValue("frameTypes").jsonObject
        assertEquals(FrameType.entries.size, types.size)
        for ((name, code) in types) {
            assertEquals("code of $name", code.jsonPrimitive.int, FrameType.valueOf(name).code)
        }
    }

    @Test
    fun validFramesEncodeToTheExpectedBytes() {
        for (v in TestVectors.array("frames")) {
            val f = v.jsonObject
            val name = f.getValue("name").jsonPrimitive.content
            val type = FrameType.fromCode(f.getValue("type").jsonPrimitive.int)!!
            val payload = f.getValue("payloadHex").jsonPrimitive.content.hexToBytes()
            val encoded = FrameCodec.encode(type, f.getValue("seq").jsonPrimitive.long, payload)
            assertEquals(name, f.getValue("frameHex").jsonPrimitive.content, encoded.toHex())
        }
    }

    @Test
    fun validFramesDecodeBackToTheirFields() {
        for (v in TestVectors.array("frames")) {
            val f = v.jsonObject
            val name = f.getValue("name").jsonPrimitive.content
            val seq = f.getValue("seq").jsonPrimitive.long
            val bytes = f.getValue("frameHex").jsonPrimitive.content.hexToBytes()
            val reader = FrameReader(ByteArrayInputStream(bytes), startSeq = seq)
            val frame = reader.read()
            assertNotNull(name, frame)
            assertEquals(name, f.getValue("type").jsonPrimitive.int, frame!!.type.code)
            assertEquals(name, seq, frame.seq)
            assertArrayEquals(name, f.getValue("payloadHex").jsonPrimitive.content.hexToBytes(), frame.payload)
            assertNull("$name: a clean end of stream must read as null", reader.read())
        }
    }

    @Test
    fun invalidFramesAreRejectedWithTheDocumentedCode() {
        val cases = TestVectors.array("invalidFrames")
        assertTrue(cases.size >= 10)
        for (v in cases) {
            val f = v.jsonObject
            val name = f.getValue("name").jsonPrimitive.content
            val bytes = f.getValue("hex").jsonPrimitive.content.hexToBytes()
            val reader = FrameReader(ByteArrayInputStream(bytes), startSeq = f.getValue("expectedSeq").jsonPrimitive.long)
            try {
                reader.read()
                throw AssertionError("$name: expected a ProtocolException")
            } catch (e: ProtocolException) {
                assertEquals(name, f.getValue("error").jsonPrimitive.content, e.code)
            }
        }
    }

    @Test
    fun dataChunksEncodeAndParse() {
        for (v in TestVectors.array("dataChunks")) {
            val c = v.jsonObject
            val id = c.getValue("transferId").jsonPrimitive.long
            val offset = c.getValue("offset").jsonPrimitive.long
            val data = c.getValue("dataHex").jsonPrimitive.content.hexToBytes()
            val payload = c.getValue("payloadHex").jsonPrimitive.content.hexToBytes()

            assertEquals(c.getValue("payloadHex").jsonPrimitive.content, DataChunk.encode(id, offset, data).toHex())

            val parsed = DataChunk.parse(payload)
            assertEquals(id, parsed.transferId)
            assertEquals(offset, parsed.offset)
            assertArrayEquals(data, payload.copyOfRange(parsed.dataStart, payload.size))
        }
    }

    @Test
    fun dataChunkRejectsShortAndNegativeOffsetPayloads() {
        assertProtocolError("bad_request") { DataChunk.parse(ByteArray(Protocol.DATA_PREFIX_SIZE - 1)) }
        val negative = ByteArray(Protocol.DATA_PREFIX_SIZE)
        negative[4] = 0x80.toByte() // high bit of the 64-bit offset
        assertProtocolError("bad_request") { DataChunk.parse(negative) }
    }

    @Test
    fun commitMatchesTheVectors() {
        for (v in TestVectors.array("commit")) {
            val c = v.jsonObject
            val nonce = c.getValue("nonceHex").jsonPrimitive.content.hexToBytes()
            assertEquals(c.getValue("commitHex").jsonPrimitive.content, PairingCrypto.commit(nonce).toHex())
        }
    }

    @Test
    fun sasMatchesTheVectorsAndIsSixDigits() {
        for (v in TestVectors.array("sas")) {
            val s = v.jsonObject
            val code = PairingCrypto.sas(
                s.getValue("fpPcHex").jsonPrimitive.content.hexToBytes(),
                s.getValue("fpPhHex").jsonPrimitive.content.hexToBytes(),
                s.getValue("noncePcHex").jsonPrimitive.content.hexToBytes(),
                s.getValue("noncePhHex").jsonPrimitive.content.hexToBytes(),
            )
            assertEquals(s.getValue("sas").jsonPrimitive.content, code)
            assertEquals(6, code.length)
            assertTrue(code.all { it in '0'..'9' })
        }
    }

    @Test
    fun sasChangesWhenAnyInputChanges() {
        val fpPc = ByteArray(32) { 1 }
        val fpPh = ByteArray(32) { 2 }
        val nPc = ByteArray(32) { 3 }
        val nPh = ByteArray(32) { 4 }
        val base = PairingCrypto.sas(fpPc, fpPh, nPc, nPh)
        // A one-bit change to any input must change the digest; a 6-digit code collides with probability 1e-6.
        val flipped = { a: ByteArray -> a.copyOf().also { it[0] = (it[0].toInt() xor 1).toByte() } }
        assertTrue(base != PairingCrypto.sas(flipped(fpPc), fpPh, nPc, nPh))
        assertTrue(base != PairingCrypto.sas(fpPc, flipped(fpPh), nPc, nPh))
        assertTrue(base != PairingCrypto.sas(fpPc, fpPh, flipped(nPc), nPh))
        assertTrue(base != PairingCrypto.sas(fpPc, fpPh, nPc, flipped(nPh)))
    }

    @Test
    fun sha256MatchesKnownAnswers() {
        for (v in TestVectors.array("sha256")) {
            val s = v.jsonObject
            val input = s.getValue("inputUtf8").jsonPrimitive.content.toByteArray(Charsets.UTF_8)
            assertEquals(s.getValue("hex").jsonPrimitive.content, PairingCrypto.sha256(input).toHex())
        }
    }

    @Test
    fun relativePathRulesMatchTheVectors() {
        val paths = TestVectors.obj("relativePaths")
        for (p in paths.getValue("valid").jsonArray) {
            val path = p.jsonPrimitive.content
            val segments = PathRules.splitRelative(path)
            assertEquals(path, if (path.isEmpty()) emptyList<String>() else path.split("/"), segments)
        }
        for (p in paths.getValue("invalid").jsonArray) {
            val path = p.jsonPrimitive.content
            try {
                PathRules.splitRelative(path)
                throw AssertionError("expected rejection of ${path.take(40).toCharArray().map { it.code }}")
            } catch (e: ProtocolException) {
                assertEquals("bad_request", e.code)
            }
        }
    }

    @Test
    fun packageNameRulesMatchTheVectors() {
        val names = TestVectors.obj("packageNames")
        for (n in names.getValue("valid").jsonArray) {
            assertTrue(n.jsonPrimitive.content, PathRules.isValidPackageName(n.jsonPrimitive.content))
        }
        for (n in names.getValue("invalid").jsonArray) {
            assertTrue("'${n.jsonPrimitive.content}' must be rejected", !PathRules.isValidPackageName(n.jsonPrimitive.content))
        }
    }

    @Test
    fun writerNumbersFramesConsecutivelyAndReaderAcceptsThem() {
        val out = ByteArrayOutputStream()
        val writer = FrameWriter(out)
        writer.write(FrameType.PING, ByteArray(0))
        writer.write(FrameType.REQUEST, "{}".toByteArray())
        writer.write(FrameType.BYE, ByteArray(0))

        val reader = FrameReader(ByteArrayInputStream(out.toByteArray()))
        assertEquals(listOf(1L, 2L, 3L), generateSequence { reader.read() }.map { it.seq }.toList())
    }

    @Test
    fun replayedFrameIsRejected() {
        val one = FrameCodec.encode(FrameType.PING, 1, ByteArray(0))
        val reader = FrameReader(ByteArrayInputStream(one + one))
        assertNotNull(reader.read())
        assertProtocolError("bad_seq") { reader.read() }
    }

    @Test
    fun parseHeaderRequiresAFullHeader() {
        assertProtocolError("truncated") { FrameCodec.parseHeader(ByteArray(Protocol.HEADER_SIZE - 1), 1) }
    }
}
