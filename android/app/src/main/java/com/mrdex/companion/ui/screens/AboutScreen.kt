package com.mrdex.companion.ui.screens

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import com.mrdex.companion.BuildConfig
import com.mrdex.companion.ui.ScreenColumn
import com.mrdex.companion.ui.SectionCard

@Composable
fun AboutScreen() {
    ScreenColumn("About MrDeX") {
        SectionCard("MrDeX companion") {
            Text("Version ${BuildConfig.VERSION_NAME}")
            Text("Open source under the Apache License 2.0. The source code, license texts and notices are in the project repository.")
            Text(
                "MrDeX is an independent project. It is not affiliated with, endorsed by or sponsored by Samsung Electronics. \"DeX\" is a trademark of its owner and is used here only to describe the kind of experience MrDeX offers.",
                style = MaterialTheme.typography.bodySmall,
            )
        }

        SectionCard("How it works") {
            Text("Screen mirroring and input are provided on the computer by scrcpy, using Android's own USB or wireless debugging. This companion app adds a secure, owner-approved channel for files, app lists and device status.")
            Text("Nothing in MrDeX needs root, changes system files, or bypasses your lock screen, DRM or secure windows.")
        }

        SectionCard("Third-party software") {
            Text("scrcpy (Apache License 2.0) by Genymobile and contributors, used by the Windows app.")
            Text("Android Debug Bridge from Google's platform-tools, used by the Windows app.")
            Text("AndroidX, Jetpack Compose, Kotlin and kotlinx libraries (Apache License 2.0).")
            Text(
                "Complete notices, including the licenses of components bundled with scrcpy, are listed in THIRD_PARTY_NOTICES.md in the repository and next to the Windows app.",
                style = MaterialTheme.typography.bodySmall,
            )
        }

        SectionCard("Privacy") {
            Text("No ads, no trackers, no analytics, no accounts. The app needs no internet access to do its job and sends nothing to any server run by the project.")
        }
    }
}
