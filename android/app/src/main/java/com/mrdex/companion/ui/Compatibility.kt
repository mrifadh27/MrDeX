package com.mrdex.companion.ui

import android.content.Context
import android.os.Build
import android.provider.Settings

data class CompatItem(val title: String, val status: Status, val detail: String) {
    enum class Status { OK, WARN, INFO }
}

/**
 * Reads only settings Android exposes to every app. It cannot see whether a particular computer is
 * connected, and it never changes any setting.
 */
object Compatibility {
    fun check(context: Context): List<CompatItem> {
        val resolver = context.contentResolver
        val sdk = Build.VERSION.SDK_INT
        val items = ArrayList<CompatItem>()

        items += CompatItem(
            "Android version",
            if (sdk >= 29) CompatItem.Status.OK else CompatItem.Status.WARN,
            "Android ${Build.VERSION.RELEASE} (API $sdk). The companion app needs Android 10 or newer.",
        )
        items += CompatItem(
            "Desktop Mode (virtual display)",
            if (sdk >= 30) CompatItem.Status.OK else CompatItem.Status.WARN,
            if (sdk >= 30) {
                "Android 11 or newer can host an extra virtual display. Whether apps start on it depends on the manufacturer's software; test on your phone."
            } else {
                "Needs Android 11 or newer. Screen mirroring still works."
            },
        )

        val devOptions = Settings.Global.getInt(resolver, Settings.Global.DEVELOPMENT_SETTINGS_ENABLED, 0) == 1
        items += CompatItem(
            "Developer options",
            if (devOptions) CompatItem.Status.OK else CompatItem.Status.WARN,
            if (devOptions) "Enabled." else "Off. Open Settings > About phone and tap the build number 7 times.",
        )

        val usbDebugging = Settings.Global.getInt(resolver, Settings.Global.ADB_ENABLED, 0) == 1
        items += CompatItem(
            "USB debugging",
            if (usbDebugging) CompatItem.Status.OK else CompatItem.Status.WARN,
            if (usbDebugging) "Enabled." else "Off. Turn on USB debugging in Developer options, then approve the computer on the phone.",
        )

        if (sdk >= 30) {
            val wireless = Settings.Global.getInt(resolver, "adb_wifi_enabled", 0) == 1
            items += CompatItem(
                "Wireless debugging",
                if (wireless) CompatItem.Status.OK else CompatItem.Status.INFO,
                if (wireless) "Enabled." else "Off. Only needed for wireless screen mirroring; turn it on in Developer options.",
            )
        }

        items += CompatItem(
            "Device",
            CompatItem.Status.INFO,
            "${Build.MANUFACTURER} ${Build.MODEL}. Some manufacturers add extra toggles before input control works; see docs/COMPATIBILITY.md.",
        )
        return items
    }
}
