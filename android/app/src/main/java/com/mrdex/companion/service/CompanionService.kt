package com.mrdex.companion.service

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat
import com.mrdex.companion.MainActivity
import com.mrdex.companion.R
import com.mrdex.companion.appContainer
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.launch

/**
 * Foreground service that runs the companion listener. It is only started by the owner tapping "Start"
 * in the app, always shows a notification, and the notification's action ends every session and stops
 * the listener. It never starts on boot and never restarts itself.
 */
class CompanionService : Service() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            shutDown()
            return START_NOT_STICKY
        }
        start()
        return START_NOT_STICKY
    }

    private fun start() {
        val container = appContainer
        createChannel()
        val notification = buildNotification(0, container.server.state.value.let { it is com.mrdex.companion.server.ServerState.Running })
        if (Build.VERSION.SDK_INT >= 34) {
            startForeground(NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }
        scope.launch(Dispatchers.IO) {
            container.identity.ensureCreated()
            val prefs = container.prefs.state.value
            container.server.start(prefs.port, prefs.allowLan)
        }
        scope.launch {
            combine(container.sessions.sessions, container.server.state) { sessions, state -> sessions.size to state }
                .collect { (count, state) ->
                    val running = state is com.mrdex.companion.server.ServerState.Running
                    getSystemService(NotificationManager::class.java)
                        .notify(NOTIFICATION_ID, buildNotification(count, running))
                }
        }
    }

    private fun shutDown() {
        val container = appContainer
        container.sessions.terminateAll("owner_request")
        container.pairing.close()
        container.server.stop()
        scope.cancel()
        stopForeground(STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    override fun onDestroy() {
        appContainer.server.stop()
        scope.cancel()
        super.onDestroy()
    }

    private fun createChannel() {
        val channel = NotificationChannel(
            CHANNEL_ID,
            getString(R.string.notif_channel_session),
            NotificationManager.IMPORTANCE_LOW,
        ).apply { description = getString(R.string.notif_channel_session_desc) }
        getSystemService(NotificationManager::class.java).createNotificationChannel(channel)
    }

    private fun buildNotification(sessionCount: Int, running: Boolean): Notification {
        val open = PendingIntent.getActivity(
            this, 0, Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        val stop = PendingIntent.getService(
            this, 1, Intent(this, CompanionService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        val title = if (sessionCount > 0) getString(R.string.notif_title_active) else getString(R.string.notif_title_idle)
        val text = when {
            sessionCount > 0 -> "$sessionCount active session(s). Tap to review."
            running -> getString(R.string.notif_text_idle)
            else -> "Starting..."
        }
        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(title)
            .setContentText(text)
            .setContentIntent(open)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setCategory(NotificationCompat.CATEGORY_SERVICE)
            .setVisibility(NotificationCompat.VISIBILITY_PUBLIC)
            .addAction(0, getString(R.string.notif_action_stop), stop)
            .build()
    }

    companion object {
        private const val CHANNEL_ID = "mrdex_session"
        private const val NOTIFICATION_ID = 4701
        const val ACTION_STOP = "com.mrdex.companion.action.STOP"

        fun start(context: Context) {
            ContextCompat.startForegroundService(context, Intent(context, CompanionService::class.java))
        }

        fun stop(context: Context) {
            context.startService(Intent(context, CompanionService::class.java).setAction(ACTION_STOP))
        }
    }
}
