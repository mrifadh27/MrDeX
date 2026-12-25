package com.mrdex.companion.server

import com.mrdex.companion.apps.AppCatalog
import com.mrdex.companion.files.FileService
import com.mrdex.companion.files.TransferTable
import com.mrdex.companion.protocol.FrameWriter
import com.mrdex.companion.protocol.RpcException
import com.mrdex.companion.protocol.RpcRequest
import com.mrdex.companion.protocol.jsonOf
import com.mrdex.companion.status.DeviceStatusReader
import kotlinx.serialization.json.JsonObject

/** Per-connection state handed to operation handlers. Requests on one connection are handled serially. */
class RequestContext(val session: ActiveSession, val writer: FrameWriter) {
    val transfers = TransferTable(session, writer)

    /** Set by session.end: the connection closes once the reply is written. */
    var closeAfterReply = false

    /** Runs after the reply frame is on the wire (used to start data streams that follow a reply). */
    var afterReply: (() -> Unit)? = null
}

class RequestDispatcher(
    private val status: DeviceStatusReader,
    private val apps: AppCatalog,
    private val files: FileService,
) {
    fun dispatch(ctx: RequestContext, req: RpcRequest): JsonObject = when {
        req.op == "device.status" -> status.read()
        req.op == "apps.list" -> apps.list()
        req.op == "apps.icon" -> apps.icon(req.args)
        req.op == "session.info" -> jsonOf(
            "sessionId" to ctx.session.id,
            "startedMs" to ctx.session.startedAtMs,
            "peerName" to ctx.session.computerName,
        )
        req.op == "session.end" -> {
            ctx.closeAfterReply = true
            jsonOf()
        }
        req.op.startsWith("files.") -> files.handle(ctx, req.op, req.args)
        else -> throw RpcException("unsupported_op", "Unknown operation")
    }
}
