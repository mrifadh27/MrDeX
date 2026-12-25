package com.mrdex.companion.server

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.io.IOException
import java.net.InetAddress
import java.net.SocketException
import java.util.concurrent.RejectedExecutionException
import java.util.concurrent.SynchronousQueue
import java.util.concurrent.ThreadFactory
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket

sealed interface ServerState {
    data object Stopped : ServerState
    data class Running(val port: Int, val lan: Boolean) : ServerState
    data class Failed(val message: String) : ServerState
}

/**
 * Mutual-TLS listener. By default it binds to loopback only (reachable from a USB-connected computer through
 * `adb forward`); it listens on the Wi-Fi interface only when the owner turns that on.
 */
class CompanionServer(private val env: ServerEnvironment) {
    private var serverSocket: SSLServerSocket? = null
    private var acceptThread: Thread? = null
    private var executor: ThreadPoolExecutor? = null

    private val _state = MutableStateFlow<ServerState>(ServerState.Stopped)
    val state: StateFlow<ServerState> = _state.asStateFlow()

    @Synchronized
    fun start(port: Int, allowLan: Boolean) {
        if (serverSocket != null) return
        try {
            val trustManager = PinningTrustManager(
                isPinned = { env.trusted.isTrusted(it) },
                pairingOpen = { env.pairing.isOpen() },
            )
            val sslContext = env.identity.createSslContext(trustManager)
            val bindAddress: InetAddress? = if (allowLan) null else InetAddress.getByName("127.0.0.1")
            val socket = sslContext.serverSocketFactory.createServerSocket(port, BACKLOG, bindAddress) as SSLServerSocket
            socket.needClientAuth = true
            val protocols = socket.supportedProtocols.filter { it == "TLSv1.3" || it == "TLSv1.2" }
            socket.enabledProtocols = protocols.toTypedArray()

            val pool = ThreadPoolExecutor(
                0, MAX_CONNECTIONS, 30L, TimeUnit.SECONDS, SynchronousQueue<Runnable>(),
                ThreadFactory { runnable -> Thread(runnable, "mrdex-conn").apply { isDaemon = true } },
            )
            serverSocket = socket
            executor = pool
            acceptThread = Thread({ acceptLoop(socket, pool) }, "mrdex-accept").apply {
                isDaemon = true
                start()
            }
            _state.value = ServerState.Running(socket.localPort, allowLan)
            env.log.i("Companion server listening on port ${socket.localPort} (${if (allowLan) "Wi-Fi and USB" else "USB only"})")
        } catch (e: IOException) {
            _state.value = ServerState.Failed("Could not listen on port $port. Another app may be using it.")
            env.log.e("Could not start the companion server: ${e.javaClass.simpleName}")
        } catch (e: RuntimeException) {
            _state.value = ServerState.Failed("Could not start the secure listener.")
            env.log.e("Could not start the companion server: ${e.javaClass.simpleName}")
        }
    }

    private fun acceptLoop(socket: SSLServerSocket, pool: ThreadPoolExecutor) {
        while (!socket.isClosed) {
            try {
                val client = socket.accept() as SSLSocket
                val address = client.inetAddress?.hostAddress ?: "unknown"
                if (env.limiter.isBlocked(address)) {
                    client.close()
                    continue
                }
                try {
                    pool.execute { ConnectionHandler(env).handle(client) }
                } catch (e: RejectedExecutionException) {
                    client.close()
                }
            } catch (e: SocketException) {
                if (socket.isClosed) break
            } catch (e: IOException) {
                env.log.w("Accept failed: ${e.javaClass.simpleName}")
            }
        }
    }

    @Synchronized
    fun stop() {
        env.sessions.terminateAll("service_stopped")
        try {
            serverSocket?.close()
        } catch (e: IOException) {
            // ignore
        }
        executor?.shutdown()
        serverSocket = null
        executor = null
        acceptThread = null
        if (_state.value !is ServerState.Failed) _state.value = ServerState.Stopped
    }

    private companion object {
        const val BACKLOG = 8
        const val MAX_CONNECTIONS = 8
    }
}
