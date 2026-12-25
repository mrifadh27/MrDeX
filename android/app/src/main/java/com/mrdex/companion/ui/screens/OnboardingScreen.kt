package com.mrdex.companion.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import com.mrdex.companion.AppContainer
import com.mrdex.companion.ui.Compatibility
import com.mrdex.companion.ui.ScreenColumn
import com.mrdex.companion.ui.SectionCard

private const val LAST_PAGE = 2

/**
 * Three pages: what the app does, what it will and will not ask for, and what the phone needs.
 * No permission is requested here; each one is requested later, at the moment it is needed.
 */
@Composable
fun OnboardingScreen(container: AppContainer) {
    val context = LocalContext.current
    var page by rememberSaveable { mutableIntStateOf(0) }
    val items = remember(page) { Compatibility.check(context) }

    ScreenColumn("Welcome to MrDeX") {
        Text("Step ${page + 1} of ${LAST_PAGE + 1}", style = MaterialTheme.typography.labelLarge)

        when (page) {
            0 -> SectionCard("Use your phone from your computer") {
                Text("MrDeX connects this phone to the MrDeX app on your Windows computer so you can mirror the screen, use your keyboard and mouse, and move files.")
                Text("Nothing happens until you start the companion service, pair a computer, and approve it. You can disconnect everything at any time from the notification or the Home tab.")
            }

            1 -> SectionCard("What MrDeX asks for, and when") {
                Text("Notifications: so you can always see when a computer is connected. Requested when you first tap Start.")
                Text("Folders: you pick each shared folder with Android's folder picker. MrDeX cannot see any other folder.")
                Text("Photos, videos and music: optional and read-only. Requested only if you tap Allow on the Files tab.")
                Text("Internet: used only for connections on your own network or USB. Nothing is sent to the project or any third party.")
                Text(
                    "MrDeX never bypasses your PIN, fingerprint or face unlock, and it does not use root.",
                    style = MaterialTheme.typography.bodySmall,
                )
            }

            else -> SectionCard("Check this phone") {
                CompatibilityList(items)
                Text(
                    "Screen mirroring needs USB debugging (or Wireless debugging) turned on in Developer options. MrDeX only reads these settings; it never changes them.",
                    style = MaterialTheme.typography.bodySmall,
                )
            }
        }

        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            if (page > 0) {
                OutlinedButton(onClick = { page-- }) { Text("Back") }
            }
            if (page < LAST_PAGE) {
                Button(onClick = { page++ }) { Text("Next") }
            } else {
                Button(onClick = { container.prefs.update { it.copy(onboarded = true) } }) { Text("Get started") }
            }
        }
    }
}
