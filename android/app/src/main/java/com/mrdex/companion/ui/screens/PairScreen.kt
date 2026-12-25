package com.mrdex.companion.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.mrdex.companion.AppContainer
import com.mrdex.companion.server.PairingState
import com.mrdex.companion.server.ServerState
import com.mrdex.companion.ui.ScreenColumn
import com.mrdex.companion.ui.SectionCard
import com.mrdex.companion.ui.rememberTicker

@Composable
fun PairScreen(container: AppContainer) {
    val state by container.pairing.state.collectAsStateWithLifecycle()
    val server by container.server.state.collectAsStateWithLifecycle()
    val prefs by container.prefs.state.collectAsStateWithLifecycle()
    val tick = rememberTicker()

    LaunchedEffect(tick) { container.pairing.refresh() }

    ScreenColumn("Pair with computer") {
        when (val s = state) {
            PairingState.Idle -> {
                SectionCard("How pairing works") {
                    Text("1. Open MrDeX on your Windows computer and choose Connect Device.")
                    Text("2. Tap Start pairing below, then start pairing on the computer.")
                    Text("3. Both screens show the same six-digit code. Only continue if they match.")
                    Text(
                        "Pairing is open for two minutes and allows three attempts. Nothing is shared until you approve the code.",
                        style = MaterialTheme.typography.bodySmall,
                    )
                }
                if (server !is ServerState.Running) {
                    Text("Start the companion service on the Home tab first.", color = MaterialTheme.colorScheme.error)
                }
                Button(
                    enabled = server is ServerState.Running,
                    onClick = { container.pairing.open() },
                ) { Text("Start pairing") }
            }

            is PairingState.Open -> {
                val secondsLeft = (((s.expiresAtMs - System.currentTimeMillis()) / 1000).coerceAtLeast(0)).toInt()
                SectionCard("Waiting for your computer") {
                    Text("Start pairing on the computer now. ${secondsLeft}s left, ${s.attemptsLeft} attempt(s) remaining.")
                    Text(
                        if (prefs.allowLan) {
                            "Connect over USB, or enter this phone's Wi-Fi address (shown on the Home tab) on the computer."
                        } else {
                            "Wi-Fi connections are off, so connect the phone with a USB cable. Turn Wi-Fi connections on from the Home tab to pair over the network."
                        },
                        style = MaterialTheme.typography.bodySmall,
                    )
                    Button(onClick = { container.pairing.close() }) { Text("Cancel") }
                }
            }

            is PairingState.Confirming -> {
                SectionCard("Does this code match?") {
                    Text("${s.computerName} is asking to pair.")
                    Text(
                        s.code.chunked(3).joinToString(" "),
                        fontSize = 44.sp,
                        fontFamily = FontFamily.Monospace,
                        style = MaterialTheme.typography.displaySmall,
                    )
                    Text(
                        "Compare with the code on your computer. If they differ, tap Decline: someone may be trying to intercept the connection.",
                        style = MaterialTheme.typography.bodySmall,
                    )
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Button(onClick = { container.pairing.ownerDecision(true) }) { Text("They match") }
                        OutlinedButton(onClick = { container.pairing.ownerDecision(false) }) { Text("Decline") }
                    }
                }
            }

            is PairingState.Finished -> {
                SectionCard(if (s.success) "Paired" else "Pairing did not complete") {
                    Text(s.message)
                    Button(onClick = { container.pairing.acknowledgeResult() }) { Text("OK") }
                }
            }
        }
    }
}
