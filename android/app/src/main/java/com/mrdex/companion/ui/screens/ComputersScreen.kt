package com.mrdex.companion.ui.screens

import androidx.compose.material3.AlertDialog
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.mrdex.companion.AppContainer
import com.mrdex.companion.security.TrustedComputer
import com.mrdex.companion.ui.ScreenColumn
import com.mrdex.companion.ui.SectionCard
import com.mrdex.companion.ui.formatTime

@Composable
fun ComputersScreen(container: AppContainer) {
    val computers by container.trusted.computers.collectAsStateWithLifecycle()
    var revoking by remember { mutableStateOf<TrustedComputer?>(null) }

    ScreenColumn("Trusted computers") {
        if (computers.isEmpty()) {
            SectionCard(null) { Text("No computers are paired. Use the Pair tab to add one.") }
        }
        computers.forEach { computer ->
            SectionCard(computer.name) {
                Text("Fingerprint: ${computer.fingerprintHex.take(16)}...")
                Text("Paired: ${formatTime(computer.pairedAtMs)}")
                Text("Last connected: ${formatTime(computer.lastSeenMs)}")
                OutlinedButton(onClick = { revoking = computer }) { Text("Revoke access") }
            }
        }
    }

    revoking?.let { target ->
        AlertDialog(
            onDismissRequest = { revoking = null },
            title = { Text("Revoke ${target.name}?") },
            text = { Text("It is disconnected immediately and must be paired again before it can connect.") },
            confirmButton = {
                TextButton(onClick = {
                    container.trusted.remove(target.fingerprintHex)
                    container.sessions.terminateByFingerprint(target.fingerprintHex, "trust_revoked")
                    revoking = null
                }) { Text("Revoke") }
            },
            dismissButton = { TextButton(onClick = { revoking = null }) { Text("Cancel") } },
        )
    }
}
