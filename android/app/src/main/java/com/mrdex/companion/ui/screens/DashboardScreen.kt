package com.mrdex.companion.ui.screens

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.net.ConnectivityManager
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.mrdex.companion.AppContainer
import com.mrdex.companion.server.ActiveSession
import com.mrdex.companion.server.ServerState
import com.mrdex.companion.service.CompanionService
import com.mrdex.companion.ui.ScreenColumn
import com.mrdex.companion.ui.SectionCard
import com.mrdex.companion.ui.SwitchRow
import com.mrdex.companion.ui.formatBytes
import com.mrdex.companion.ui.formatTime
import com.mrdex.companion.ui.rememberTicker
import java.net.Inet4Address

private fun lanAddresses(context: Context): List<String> {
    val cm = context.getSystemService(ConnectivityManager::class.java) ?: return emptyList()
    val network = cm.activeNetwork ?: return emptyList()
    val props = cm.getLinkProperties(network) ?: return emptyList()
    return props.linkAddresses
        .map { it.address }
        .filterIsInstance<Inet4Address>()
        .filter { !it.isLoopbackAddress }
        .mapNotNull { it.hostAddress }
}

private fun notificationsAllowed(context: Context): Boolean =
    Build.VERSION.SDK_INT < 33 ||
        ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED

@Composable
fun DashboardScreen(container: AppContainer) {
    val context = LocalContext.current
    val server by container.server.state.collectAsStateWithLifecycle()
    val sessions by container.sessions.sessions.collectAsStateWithLifecycle()
    val pending by container.sessions.pendingApproval.collectAsStateWithLifecycle()
    val prefs by container.prefs.state.collectAsStateWithLifecycle()
    val running = server is ServerState.Running

    val notificationLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {
        // Start either way: sessions stay visible inside this app even if the notification is hidden.
        CompanionService.start(context)
    }

    ScreenColumn("MrDeX") {
        pending?.let { request ->
            SectionCard("Connection request") {
                Text("${request.computerName} (${request.address}) wants to connect to this phone.")
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Button(onClick = { container.sessions.answerApproval(true) }) { Text("Allow") }
                    OutlinedButton(onClick = { container.sessions.answerApproval(false) }) { Text("Deny") }
                }
            }
        }

        SectionCard("Companion service") {
            Text(
                when (val s = server) {
                    is ServerState.Running -> "Running on port ${s.port} (${if (s.lan) "Wi-Fi and USB" else "USB only"})."
                    is ServerState.Failed -> s.message
                    ServerState.Stopped -> "Stopped. Your computer cannot connect until you start it."
                },
            )
            Button(onClick = {
                if (running) {
                    CompanionService.stop(context)
                } else if (!notificationsAllowed(context)) {
                    notificationLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
                } else {
                    CompanionService.start(context)
                }
            }) { Text(if (running) "Stop and disconnect everything" else "Start") }
            if (!notificationsAllowed(context)) {
                Text(
                    "Notifications are off, so the persistent \"computer connected\" notification will not be visible. Sessions still appear below.",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.error,
                )
            }
        }

        SectionCard("Connection") {
            SwitchRow(
                label = "Allow connections over Wi-Fi",
                description = "Off: only a USB-connected computer can reach MrDeX. On: computers on the same network can try to connect, but must still be paired.",
                checked = prefs.allowLan,
            ) { value ->
                container.prefs.update { it.copy(allowLan = value) }
                container.restartServerIfRunning()
            }
            if (prefs.allowLan && server is ServerState.Running) {
                val addresses = lanAddresses(context)
                Text(
                    if (addresses.isEmpty()) "No Wi-Fi address found." else "Address: " + addresses.joinToString { "$it:${prefs.port}" },
                    style = MaterialTheme.typography.bodyMedium,
                )
            }
        }

        SectionCard("Active sessions") {
            if (sessions.isEmpty()) {
                Text("No computer is connected.")
            } else {
                sessions.forEach { SessionRow(it) }
                OutlinedButton(onClick = { container.sessions.terminateAll("owner_request") }) { Text("Disconnect all") }
            }
        }
    }
}

@Composable
private fun SessionRow(session: ActiveSession) {
    rememberTicker() // refreshes the byte counters once a second
    androidx.compose.foundation.layout.Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Text(session.computerName, style = MaterialTheme.typography.titleSmall)
        Text(
            "From ${session.address}, since ${formatTime(session.startedAtMs)}. " +
                "Received ${formatBytes(session.bytesIn.get())}, sent ${formatBytes(session.bytesOut.get())}.",
            style = MaterialTheme.typography.bodySmall,
        )
        OutlinedButton(onClick = { session.terminate("owner_request") }) { Text("Disconnect") }
    }
}
