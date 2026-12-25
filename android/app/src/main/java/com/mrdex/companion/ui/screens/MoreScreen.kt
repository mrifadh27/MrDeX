package com.mrdex.companion.ui.screens

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.mrdex.companion.ui.MoreSub
import com.mrdex.companion.ui.ScreenColumn
import com.mrdex.companion.ui.SectionCard

@Composable
fun MoreScreen(onOpen: (MoreSub) -> Unit) {
    ScreenColumn("More") {
        SectionCard(null) {
            MoreRow("Privacy and permissions", "What your computer may do, and how to reset trust.") { onOpen(MoreSub.Privacy) }
            MoreRow("Diagnostics", "Compatibility checks and a log you can copy for troubleshooting.") { onOpen(MoreSub.Diagnostics) }
            MoreRow("About", "Version, licenses and third-party components.") { onOpen(MoreSub.About) }
        }
    }
}

@Composable
private fun MoreRow(title: String, subtitle: String, onClick: () -> Unit) {
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .clickable(onClick = onClick)
            .padding(vertical = 8.dp),
    ) {
        Text(title, style = MaterialTheme.typography.titleSmall)
        Text(subtitle, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}
