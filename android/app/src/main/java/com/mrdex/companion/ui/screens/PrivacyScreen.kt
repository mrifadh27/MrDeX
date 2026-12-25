package com.mrdex.companion.ui.screens

import androidx.compose.material3.AlertDialog
import androidx.compose.material3.MaterialTheme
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
import com.mrdex.companion.ui.ScreenColumn
import com.mrdex.companion.ui.SectionCard
import com.mrdex.companion.ui.SwitchRow

@Composable
fun PrivacyScreen(container: AppContainer) {
    val prefs by container.prefs.state.collectAsStateWithLifecycle()
    var confirmReset by remember { mutableStateOf(false) }

    ScreenColumn("Privacy and permissions") {
        SectionCard("What a paired computer may do") {
            SwitchRow(
                label = "Ask me before each connection",
                description = "A paired computer waits until you tap Allow on this phone.",
                checked = prefs.requireApproval,
            ) { value -> container.prefs.update { it.copy(requireApproval = value) } }
            SwitchRow(
                label = "Allow adding and renaming files",
                description = "Uploads, new folders, renames and copies inside the folders you share.",
                checked = prefs.allowChanges,
            ) { value -> container.prefs.update { it.copy(allowChanges = value) } }
            SwitchRow(
                label = "Allow deleting and moving files",
                description = "Off by default. The computer also asks you to confirm each deletion.",
                checked = prefs.allowDelete,
            ) { value -> container.prefs.update { it.copy(allowDelete = value) } }
        }

        SectionCard("What MrDeX keeps") {
            Text("MrDeX has no accounts, ads, analytics or telemetry, and it does not send anything to the internet.")
            Text("It stores: a private key for this phone (in the Android Keystore), the computers you paired, the folders you chose to share, and these switches.")
            Text(
                "Clipboard contents, keystrokes and file contents are never written to the log.",
                style = MaterialTheme.typography.bodySmall,
            )
        }

        SectionCard("Reset trust") {
            Text("Creates a new identity for this phone and removes every paired computer. Each computer must pair again.")
            OutlinedButton(onClick = { confirmReset = true }) { Text("Reset phone identity") }
        }
    }

    if (confirmReset) {
        AlertDialog(
            onDismissRequest = { confirmReset = false },
            title = { Text("Reset phone identity?") },
            text = { Text("All connected computers are disconnected now and all pairings are removed.") },
            confirmButton = {
                TextButton(onClick = {
                    container.resetPhoneIdentity()
                    confirmReset = false
                }) { Text("Reset") }
            },
            dismissButton = { TextButton(onClick = { confirmReset = false }) { Text("Cancel") } },
        )
    }
}
