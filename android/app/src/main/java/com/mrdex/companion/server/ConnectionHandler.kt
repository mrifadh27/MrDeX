package com.mrdex.companion.server

import android.os.Build
import com.mrdex.companion.diagnostics.DiagnosticsLog
import com.mrdex.companion.protocol.Frame
import com.mrdex.companion.protocol.FrameReader
import com.mrdex.companion.protocol.FrameType
import com.mrdex.companion.protocol.FrameWriter
import com.mrdex.companion.protocol.Hello
import com.mrdex.companion.protocol.HelloOk
import com.mrdex.companion.protocol.PairMessage
import com.mrdex.companion.protocol.PairingCrypto
import com.mrdex.companion.protocol.Protocol
import com.mrdex.companion.protocol.ProtocolException
import com.mrdex.companion.protocol.RpcError
import com.mrdex.companion.protocol.RpcException
import com.mrdex.companion.protocol.RpcRequest
import com.mrdex.companion.protocol.RpcResponse
import com.mrdex.companion.protocol.Validation
import com.mrdex.companion.protocol.Wire
import com.mrdex.companion.protocol.hexToBytes
import com.mrdex.companion.protocol.jsonOf
import com.mrdex.companion.protocol.toBytes
import com.mrdex.companion.protocol.toHex
import com.mrdex.companion.security.DeviceIdentity
import com.mrdex.companion.security.RateLimiter
import com.mrdex.companion.security.TrustedComputer
import com.mrdex.companion.security.TrustedComputers
import com.mrdex.companion.settings.Prefs
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeoutOrNull
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.IOException
import java.net.SocketTimeoutException
import java.security.cert.X509Certificate
import javax.net.ssl.SSLException
import javax.net.ssl.SSLPeerUnverifiedException
import javax.net.ssl.SSLSocket

class ServerEnvironment(
    val identity: DeviceIdentity,
    val trusted: TrustedComputers,
    val pairing: PairingController,
    val sessions: SessionRegistry,
    val prefs: Prefs,
    val limiter: RateLimiter,
    val log: DiagnosticsLog,
    val dispatcher: RequestDispatcher,
    val deviceName: String,
    val appVersion: String,
)

/**
 * One TLS connection from a computer: handshake, then either numeric-comparison pairing or an
 * authenticated session. A connection is only ever treated as authenticated if its client certificate
 * fingerprint was pinned at pairing.
 */
class ConnectionHandler(private val env: ServerEnvironment) {

    fun handle(socket: SSLSocket) {
        val address = socket.inetAddress?.hostAddress ?: "unknown"
        var writerRef: FrameWriter? = null
        var session: ActiveSession? = null
        var context: RequestContext? = null
        try {
            socket.soTimeout = HANDSHAKE_TIMEOUT_MS
            socket.startHandshake()
            val peerFingerprint = peerFingerprint(socket)
            val reader = FrameReader(BufferedInputStream(socket.inputStream, BUFFER_SIZE))
            val writer = FrameWriter(BufferedOutputStream(socket.outputStream, BUFFER_SIZE))
            writerRef = writer

            val first = reader.read() ?: return
            if (first.type != FrameType.HELLO) throw ProtocolException("bad_request", "HELLO expected")
            val hello = Validation.hello(Wire.decode(Hello.serializer(), first.payload))

            if (hello.mode == "pair") {
                runPairing(hello, peerFingerprint, address, reader, writer, socket)
                return
            }

            if (!env.trusted.isTrusted(peerFingerprint)) {
                sendError(writer, "untrusted", "This computer is not paired with this phone.")
                env.limiter.recordFailure(address)
                env.log.w("Rejected a connection from an unpaired computer at $address")
                return
            }
            if (env.prefs.state.value.requireApproval &&
                !env.sessions.awaitApproval(hello.name, address, APPROVAL_TIMEOUT_MS)
            ) {
                sendError(writer, "permission_denied", "The phone owner did not approve this connection.")
                return
            }
            val active = env.sessions.register(hello.name, peerFingerprint, address) { reason ->
                notifyAndClose(writer, socket, reason)
            }
            if (active == null) {
                sendError(writer, "rate_limited", "Too many active sessions.")
                return
            }
            session = active
            env.trusted.touch(peerFingerprint, address)
            env.limiter.recordSuccess(address)

            writer.write(FrameType.HELLO_OK, Wire.encode(HelloOk.serializer(), helloOk()))
            socket.soTimeout = IDLE_TIMEOUT_MS
            val requestContext = RequestContext(active, writer)
            context = requestContext
            serve(reader, writer, requestContext, active)
        } catch (e: ProtocolException) {
            writerRef?.let { sendError(it, wireCode(e.code), e.message ?: e.code) }
            if (session == null) env.limiter.recordFailure(address)
            env.log.w("Protocol error from $address: ${e.code}")
        } catch (e: RpcException) {
            // Should not escape request handling; if one does, the link is closed rather than the thread killed.
            writerRef?.let { sendError(it, e.code, e.message ?: e.code) }
            env.log.w("Operation error outside a request from $address: ${e.code}")
        } catch (e: SSLException) {
            env.limiter.recordFailure(address)
            env.log.w("TLS handshake failed from $address")
        } catch (e: SocketTimeoutException) {
            env.log.i("Connection from $address timed out")
        } catch (e: IOException) {
            env.log.i("Connection from $address closed")
        } finally {
            context?.transfers?.cancelAll()
            session?.let { env.sessions.unregister(it.id) }
            closeQuietly(socket)
        }
    }

    // ------------------------------------------------------------------ session

    private fun serve(reader: FrameReader, writer: FrameWriter, ctx: RequestContext, session: ActiveSession) {
        while (!session.terminated) {
            val frame = reader.read() ?: return
            session.bytesIn.addAndGet((Protocol.HEADER_SIZE + frame.payload.size).toLong())
            when (frame.type) {
                FrameType.PING -> {
                    if (frame.payload.size > MAX_PING_PAYLOAD) throw ProtocolException("bad_request", "PING payload too large")
                    writer.write(FrameType.PONG, frame.payload)
                }
                FrameType.REQUEST -> {
                    handleRequest(frame, writer, ctx)
                    if (ctx.closeAfterReply) return
                }
                FrameType.DATA -> ctx.transfers.onData(frame.payload)
                FrameType.BYE -> return
                else -> throw ProtocolException("bad_request", "Unexpected frame type")
            }
        }
    }

    private fun handleRequest(frame: Frame, writer: FrameWriter, ctx: RequestContext) {
        val request: RpcRequest = try {
            Wire.decode(RpcRequest.serializer(), frame.payload)
        } catch (e: ProtocolException) {
            writeResponse(writer, RpcResponse(0, false, error = RpcError("bad_request", "Malformed request")))
            return
        }
        ctx.afterReply = null
        val response = try {
            Validation.request(request)
            RpcResponse(request.id, true, result = env.dispatcher.dispatch(ctx, request))
        } catch (e: RpcException) {
            failure(request, e.code, e.message)
        } catch (e: ProtocolException) {
            failure(request, wireCode(e.code), e.message)
        } catch (e: SecurityException) {
            failure(request, "permission_denied", "Android denied access to that item")
        } catch (e: IOException) {
            failure(request, "io_error", "An I/O error occurred")
        } catch (e: RuntimeException) {
            env.log.e("Unexpected ${e.javaClass.simpleName} while handling ${request.op}")
            failure(request, "internal", "Unexpected error on the phone")
        }
        if (!response.ok) ctx.afterReply = null
        writeResponse(writer, response)
        ctx.afterReply?.invoke()
        ctx.afterReply = null
    }

    private fun failure(request: RpcRequest, code: String, message: String?) =
        RpcResponse(request.id.coerceAtLeast(0), false, error = RpcError(code, (message ?: code).take(200)))

    private fun writeResponse(writer: FrameWriter, response: RpcResponse) {
        var bytes = Wire.encode(RpcResponse.serializer(), response)
        if (bytes.size > Protocol.MAX_PAYLOAD) {
            bytes = Wire.encode(
                RpcResponse.serializer(),
                RpcResponse(response.id, false, error = RpcError("too_large", "The result is too large; request a smaller page")),
            )
        }
        writer.write(FrameType.RESPONSE, bytes)
    }

    // ------------------------------------------------------------------ pairing

    private fun runPairing(
        hello: Hello,
        peerFingerprint: String,
        address: String,
        reader: FrameReader,
        writer: FrameWriter,
        socket: SSLSocket,
    ) {
        if (!env.pairing.beginAttempt()) {
            sendError(writer, "pairing_closed", "Pairing is not open on the phone. Open MrDeX and tap \"Pair with computer\".")
            env.limiter.recordFailure(address)
            return
        }
        var success = false
        var message = "Pairing did not complete"
        try {
            socket.soTimeout = PAIRING_TIMEOUT_MS
            writer.write(FrameType.HELLO_OK, Wire.encode(HelloOk.serializer(), helloOk()))

            val commit = hex32(readPair(reader, "commit").commit)
            val nonceB = PairingCrypto.newNonce()
            writer.write(FrameType.PAIR, pairBytes(PairMessage(step = "nonce", nonce = nonceB.toHex())))

            val nonceA = hex32(readPair(reader, "reveal").nonce)
            if (!PairingCrypto.constantTimeEquals(PairingCrypto.commit(nonceA), commit)) {
                throw ProtocolException("bad_request", "Commitment mismatch")
            }

            // Both screens now show this code; the owner confirms it matches.
            val code = PairingCrypto.sas(peerFingerprint.hexToBytes(), env.identity.fingerprint(), nonceA, nonceB)
            val ownerDecision = env.pairing.presentCode(hello.name, code)
            val ownerAccepted = runBlocking { withTimeoutOrNull(PairingController.WINDOW_MS) { ownerDecision.await() } } ?: false
            writer.write(FrameType.PAIR, pairBytes(PairMessage(step = "decision", accepted = ownerAccepted)))
            if (!ownerAccepted) {
                message = "Pairing was declined on the phone"
                return
            }

            val computerDecision = readPair(reader, "decision")
            if (computerDecision.accepted != true) {
                message = "Pairing was declined on the computer"
                return
            }
            val now = System.currentTimeMillis()
            env.trusted.add(TrustedComputer(peerFingerprint, hello.name, now, now, address))
            writer.write(FrameType.PAIR, pairBytes(PairMessage(step = "done")))
            success = true
            message = "Paired with ${hello.name}"
            env.log.i("Paired with a new computer")
        } finally {
            env.pairing.endAttempt(success, message)
            if (success) env.limiter.recordSuccess(address) else env.limiter.recordFailure(address)
        }
    }

    private fun readPair(reader: FrameReader, expectedStep: String): PairMessage {
        val frame = reader.read() ?: throw ProtocolException("truncated")
        if (frame.type != FrameType.PAIR) throw ProtocolException("bad_request", "Pairing message expected")
        val message = Wire.decode(PairMessage.serializer(), frame.payload)
        if (message.step != expectedStep) throw ProtocolException("bad_request", "Unexpected pairing step")
        return message
    }

    private fun hex32(value: String?): ByteArray {
        if (value == null || value.length != 64) throw ProtocolException("bad_request", "Invalid pairing value")
        return try {
            value.hexToBytes()
        } catch (e: IllegalArgumentException) {
            throw ProtocolException("bad_request", "Invalid pairing value")
        }
    }

    private fun pairBytes(message: PairMessage) = Wire.encode(PairMessage.serializer(), message)

    // ------------------------------------------------------------------ helpers

    private fun peerFingerprint(socket: SSLSocket): String {
        val certificates = try {
            socket.session.peerCertificates
        } catch (e: SSLPeerUnverifiedException) {
            throw ProtocolException("untrusted", "No client certificate")
        }
        val leaf = certificates.firstOrNull() as? X509Certificate
            ?: throw ProtocolException("untrusted", "No client certificate")
        return PairingCrypto.sha256(leaf.encoded).toHex()
    }

    private fun helloOk() = HelloOk(
        protocol = Protocol.VERSION,
        name = env.deviceName.ifBlank { "Android device" }.take(64),
        androidVersion = Build.VERSION.RELEASE.take(16),
        sdk = Build.VERSION.SDK_INT,
        appVersion = env.appVersion.take(32),
        serverTimeMs = System.currentTimeMillis(),
        capabilities = listOf("files", "apps", "status"),
    )

    private fun sendError(writer: FrameWriter, code: String, message: String) {
        try {
            writer.write(FrameType.ERROR, Wire.encode(RpcError.serializer(), RpcError(code, message.take(200))))
        } catch (e: IOException) {
            // peer already gone
        }
    }

    /** Runs on its own thread: the owner's "Disconnect" tap arrives on the UI thread, where sockets are off limits. */
    private fun notifyAndClose(writer: FrameWriter, socket: SSLSocket, reason: String) {
        Thread({
            try {
                writer.write(FrameType.EVENT, jsonOf("event" to "session.terminated", "reason" to reason).toBytes())
            } catch (e: Exception) {
                // best effort
            }
            closeQuietly(socket)
        }, "mrdex-terminate").apply { isDaemon = true }.start()
    }

    private fun closeQuietly(socket: SSLSocket) {
        try {
            socket.close()
        } catch (e: IOException) {
            // ignore
        }
    }

    private fun wireCode(code: String): String = when (code) {
        "bad_seq" -> "replay_or_reorder"
        "bad_magic", "bad_version", "bad_type", "bad_flags", "truncated" -> "bad_request"
        else -> code
    }

    private companion object {
        const val BUFFER_SIZE = 64 * 1024
        const val HANDSHAKE_TIMEOUT_MS = 15_000
        const val IDLE_TIMEOUT_MS = 60_000
        const val PAIRING_TIMEOUT_MS = 135_000
        const val APPROVAL_TIMEOUT_MS = 30_000L
        const val MAX_PING_PAYLOAD = 1024
    }
}
