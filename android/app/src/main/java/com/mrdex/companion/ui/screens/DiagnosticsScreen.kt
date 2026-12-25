package com.mrdex.companion.ui.screens

import android.content.ClipData
import android.content.ClipboardManager
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.mrdex.companion.AppContainer
import com.mrdex.companion.ui.CompatItem
import com.mrdex.companion.ui.Compatibility
import com.mrdex.companion.ui.ScreenColumn
import com.mrdex.companion.ui.SectionCard

@Composable
fun DiagnosticsScreen(container: AppContainer) {
    val context = LocalContext.current
    val lines by container.log.lines.collectAsStateWithLifecycle()
    var recheck by remember { mutableIntStateOf(0) }
    val items = remember(recheck) { Compatibility.check(context) }

    ScreenColumn("Diagnostics") {
        SectionCard("This phone") {
            CompatibilityList(items)
            OutlinedButton(onClick = { recheck++ }) { Text("Check again") }
        }

        SectionCard("Log") {
            Text(
                "Addresses and identifiers are shortened before they are logged. Copying the log is your choice; nothing is sent anywhere.",
                style = MaterialTheme.typography.bodySmall,
            )
            if (lines.isEmpty()) {
                Text("Nothing logged yet.")
            } else {
                Text(
                    lines.takeLast(80).joinToString("\n"),
                    style = MaterialTheme.typography.bodySmall,
                    fontFamily = FontFamily.Monospace,
                )
            }
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(
                    enabled = lines.isNotEmpty(),
                    onClick = {
                        val clipboard = context.getSystemService(ClipboardManager::class.java)
                        clipboard?.setPrimaryClip(ClipData.newPlainText("MrDeX log", container.log.asText()))
                    },
                ) { Text("Copy log") }
            }
        }
    }
}

/** Shared by Diagnostics and Onboarding. */
@Composable
internal fun CompatibilityList(items: List<CompatItem>) {
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        items.forEach { item ->
            val marker = when (item.status) {
                CompatItem.Status.OK -> "OK"
                CompatItem.Status.WARN -> "Action needed"
                CompatItem.Status.INFO -> "Note"
            }
            Column {
                Text("${item.title}: $marker", style = MaterialTheme.typography.titleSmall)
                Text(item.detail, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
    }
}
