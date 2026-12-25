package com.mrdex.companion

import android.content.Context
import android.os.Build
import com.mrdex.companion.apps.AppCatalog
import com.mrdex.companion.diagnostics.DiagnosticsLog
import com.mrdex.companion.files.FileRootStore
import com.mrdex.companion.files.FileService
import com.mrdex.companion.files.MediaStoreFiles
import com.mrdex.companion.security.DeviceIdentity
import com.mrdex.companion.security.RateLimiter
import com.mrdex.companion.security.SecureStore
import com.mrdex.companion.security.TrustedComputers
import com.mrdex.companion.server.CompanionServer
import com.mrdex.companion.server.PairingController
import com.mrdex.companion.server.RequestDispatcher
import com.mrdex.companion.server.ServerEnvironment
import com.mrdex.companion.server.ServerState
import com.mrdex.companion.server.SessionRegistry
import com.mrdex.companion.settings.Prefs
import com.mrdex.companion.status.DeviceStatusReader
import java.io.File
import java.util.concurrent.Executors

/** Manual dependency wiring; there is exactly one container per process. */
class AppContainer(val context: Context) {
    val log = DiagnosticsLog()
    val prefs = Prefs(context)
    val identity = DeviceIdentity()
    private val secureStore = SecureStore(File(context.filesDir, "secure"))
    val trusted = TrustedComputers(secureStore, log)
    val pairing = PairingController()
    val sessions = SessionRegistry(log)
    val roots = FileRootStore(context)
    val media = MediaStoreFiles(context)

    private val limiter = RateLimiter(maxFailures = 5, windowMs = 60_000, blockMs = 60_000)
    private val files = FileService(context, roots, media, prefs)
    private val dispatcher = RequestDispatcher(DeviceStatusReader(context), AppCatalog(context), files)

    val server = CompanionServer(
        ServerEnvironment(
            identity = identity,
            trusted = trusted,
            pairing = pairing,
            sessions = sessions,
            prefs = prefs,
            limiter = limiter,
            log = log,
            dispatcher = dispatcher,
            deviceName = Build.MODEL ?: "Android device",
            appVersion = BuildConfig.VERSION_NAME.substringBefore('-'),
        ),
    )

    /** Keystore and socket work must not run on the main thread. */
    private val background = Executors.newSingleThreadExecutor { runnable ->
        Thread(runnable, "mrdex-background").apply { isDaemon = true }
    }

    /** Applies a changed port / Wi-Fi setting to a running server. */
    fun restartServerIfRunning() {
        background.execute {
            if (server.state.value is ServerState.Running) {
                server.stop()
                server.start(prefs.state.value.port, prefs.state.value.allowLan)
            }
        }
    }

    /**
     * Replaces this phone's identity key. Every computer's pin becomes invalid, so all trust entries are
     * removed and all sessions end first; a running server is restarted with the new certificate.
     */
    fun resetPhoneIdentity() {
        background.execute {
            val wasRunning = server.state.value is ServerState.Running
            sessions.terminateAll("trust_revoked")
            if (wasRunning) server.stop()
            trusted.removeAll()
            identity.reset()
            log.i("Phone identity was reset; all computers must pair again")
            if (wasRunning) server.start(prefs.state.value.port, prefs.state.value.allowLan)
        }
    }
}
