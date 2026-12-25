package com.mrdex.companion.protocol

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test

class MessagesTest {
    private fun hello(json: String): Hello = Wire.decode(Hello.serializer(), json.toByteArray())

    private val validHello = """{"protocol":1,"role":"windows","name":"DESKTOP-1","appVersion":"1.0.0"}"""

    @Test
    fun helloDecodesAndDefaultsToSessionMode() {
        val h = Validation.hello(hello(validHello))
        assertEquals("session", h.mode)
        assertEquals("DESKTOP-1", h.name)
    }

    @Test
    fun unknownFieldsAreRejected() {
        assertProtocolError("bad_request") {
            hello("""{"protocol":1,"role":"windows","name":"PC","appVersion":"1.0.0","extra":true}""")
        }
    }

    @Test
    fun missingFieldsAndWrongTypesAreRejected() {
        assertProtocolError("bad_request") { hello("""{"protocol":1,"role":"windows","name":"PC"}""") }
        assertProtocolError("bad_request") { hello("""{"protocol":"1","role":"windows","name":"PC","appVersion":"1.0.0"}""") }
        assertProtocolError("bad_request") { hello("not json") }
        assertProtocolError("bad_request") { hello("") }
    }

    @Test
    fun helloValidationRules() {
        fun check(h: Hello) = Validation.hello(h)
        val ok = Hello(1, "windows", "PC", "1.0.0")
        check(ok)
        check(ok.copy(appVersion = "1.2.3-beta.1"))
        check(ok.copy(mode = "pair"))

        assertProtocolError("bad_request") { check(ok.copy(protocol = 2)) }
        assertProtocolError("bad_request") { check(ok.copy(role = "android")) }
        assertProtocolError("bad_request") { check(ok.copy(name = "")) }
        assertProtocolError("bad_request") { check(ok.copy(name = "x".repeat(65))) }
        assertProtocolError("bad_request") { check(ok.copy(name = "bad\nname")) }
        assertProtocolError("bad_request") { check(ok.copy(appVersion = "1.0")) }
        assertProtocolError("bad_request") { check(ok.copy(appVersion = "latest")) }
        assertProtocolError("bad_request") { check(ok.copy(mode = "admin")) }
    }

    @Test
    fun requestValidationRules() {
        val args = JsonObject(emptyMap())
        for (op in Validation.knownOps) Validation.request(RpcRequest(1, op, args))

        assertProtocolError("bad_request") { Validation.request(RpcRequest(0, "device.status", args)) }
        assertProtocolError("bad_request") { Validation.request(RpcRequest(-5, "device.status", args)) }
        assertProtocolError("unsupported_op") { Validation.request(RpcRequest(1, "shell.exec", args)) }
        assertProtocolError("unsupported_op") { Validation.request(RpcRequest(1, "", args)) }
    }

    @Test
    fun noShellOrArbitraryPathOperationsExist() {
        for (op in Validation.knownOps) {
            assertFalse(op, op.startsWith("shell") || op.contains("exec") || op.contains("install"))
        }
    }

    @Test
    fun requestRequiresArgsObject() {
        assertProtocolError("bad_request") {
            Wire.decode(RpcRequest.serializer(), """{"id":1,"op":"device.status"}""".toByteArray())
        }
        val r = Wire.decode(RpcRequest.serializer(), """{"id":7,"op":"files.list","args":{"root":"saf-1"}}""".toByteArray())
        assertEquals(7L, r.id)
        assertEquals("saf-1", (r.args["root"] as JsonPrimitive).content)
    }

    @Test
    fun responseOmitsNullFieldsWhenEncoding() {
        val ok = Wire.encode(RpcResponse.serializer(), RpcResponse(3, true, JsonObject(mapOf("a" to JsonPrimitive(1)))))
        assertEquals("""{"id":3,"ok":true,"result":{"a":1}}""", ok.toString(Charsets.UTF_8))

        val err = Wire.encode(RpcResponse.serializer(), RpcResponse(4, false, error = RpcError("not_found", "Not found")))
        assertEquals("""{"id":4,"ok":false,"error":{"code":"not_found","message":"Not found"}}""", err.toString(Charsets.UTF_8))
    }

    @Test
    fun pairMessagesRoundTrip() {
        val encoded = Wire.encode(PairMessage.serializer(), PairMessage(step = "commit", commit = "ab".repeat(32)))
        val decoded = Wire.decode(PairMessage.serializer(), encoded)
        assertEquals("commit", decoded.step)
        assertTrue(decoded.nonce == null && decoded.accepted == null)
    }

    @Test
    fun jsonOfDropsNullsAndKeepsLists() {
        val obj = jsonOf("a" to 1, "b" to null, "c" to listOf("x", 2), "d" to true)
        assertEquals("""{"a":1,"c":["x",2],"d":true}""", obj.toBytes().toString(Charsets.UTF_8))
    }

    @Test
    fun argumentHelpersRejectWrongTypes() {
        val args = jsonOf("s" to "text", "n" to 5L, "b" to true, "numString" to JsonPrimitive("5"))
        assertEquals("text", args.reqString("s"))
        assertEquals(5L, args.reqLong("n"))
        assertEquals(true, args.optBool("b", false))
        assertEquals(9L, args.optLong("missing", 9L))
        assertEquals(null, args.optString("missing"))

        fun expectBadRequest(block: () -> Unit) {
            try {
                block()
                fail("expected RpcException")
            } catch (e: RpcException) {
                assertEquals("bad_request", e.code)
            }
        }
        expectBadRequest { args.reqString("missing") }
        expectBadRequest { args.reqString("n") } // a number is not a string
        expectBadRequest { args.reqLong("s") }
        expectBadRequest { args.reqLong("numString") } // a numeric string is not a number
        expectBadRequest { args.optBool("s", false) }
        expectBadRequest { jsonOf("s" to "x".repeat(10)).reqString("s", maxLen = 5) }
    }
}
