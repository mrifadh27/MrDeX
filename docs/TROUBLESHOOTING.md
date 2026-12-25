# Troubleshooting

MrDeX also explains many of these problems itself: on the **Diagnostics** page, **Run checks** tests adb, scrcpy, discovery and pairing, and you can paste an error message
or log into **Explain a problem**.

## Connecting

| What you see | Why | What to do |
| --- | --- | --- |
| Phone listed as "unauthorized" | The phone has not approved this computer | Unlock the phone and tap **Allow** on "Allow USB debugging?" (tick *Always allow*). No prompt? Unplug, Developer options, **Revoke USB debugging authorizations**, plug in again |
| "offline" | adb and the phone lost sync | Unplug and replug, toggle USB debugging off and on, or **Restart adb** on Connect Device |
| "no permissions" or nothing appears | Charge-only cable, wrong USB mode or missing driver | Use a data cable, set USB mode to File transfer, try another port; install the phone maker's USB driver if Windows does not recognise the phone |
| "More than one device" | Several phones are attached | Pick the one you want on Connect Device |
| "adb server version doesn't match" | Another program started a different adb | Close Android Studio and other phone tools, then **Restart adb** |
| "cannot connect to daemon" | adb could not start | **Restart adb**; check that security software allows `adb.exe` and that nothing else uses port 5037 |
| Wi-Fi connect refused or times out | Different networks, guest Wi-Fi isolation, Wireless debugging off or its port changed | Same normal Wi-Fi network; keep the Wireless debugging screen open; use the address and port shown there |
| Pairing code rejected | Code and port change each time the dialog opens | Open *Pair device with pairing code* again and type the new values |
| Wi-Fi phone is not found automatically | mDNS blocked by the router or firewall | Use the six-digit code and **Connect to an address** with the IP:port shown on the phone |
| "This computer is not paired" | The phone forgot this PC, or the identity was reset | Pair the companion again from Connect Device |

## Mirroring and control

| What you see | What to do |
| --- | --- |
| "Could not open video encoder" | MrDeX already lowered the quality; choose Battery Saver or H.264, close apps using the camera or screen recording |
| Picture works, touch and keyboard do nothing | Some phone makers need an extra Developer-options switch for input over USB debugging; look for one |
| No sound | Audio needs Android 11 or newer; check the Audio setting; some apps block audio capture |
| Black picture in one app | The app marks its content as secure (banking, DRM video). MrDeX respects that and cannot show it |
| Stutter over Wi-Fi | Use USB, or a lower preset, or 5 GHz Wi-Fi close to the router |
| The quality shown is lower than the preset | The phone could not do the preset; the page shows what it actually got |

## Desktop Mode

| What you see | What to do |
| --- | --- |
| Button disabled with "needs Android 11" | Virtual displays need Android 11 (API 30) or newer |
| An app opens on the phone screen instead, or not at all | Some apps (and some phone makers) refuse secondary displays. Try another app, or the other *Layout* on the Desktop Mode page |
| Window cannot be resized | The app or phone maker does not allow it. MrDeX does not pretend otherwise |

## Screen-off mode

| What you see | What to do |
| --- | --- |
| The phone screen is black after unplugging or a crash | Press the phone's power button. MrDeX also turns the screen back on the next time it sees the phone (Android 15 and newer; older versions use scrcpy's own option, which ends with the mirror) |
| MrDeX turned the screen back on by itself | The phone was not charging and became hot or low on battery. Thresholds are in Settings |
| The phone is locked when the screen comes back | By design. MrDeX never unlocks the phone |

## Files

| What you see | What to do |
| --- | --- |
| No folders listed | Open MrDeX on the phone, **Files** tab, and add folders (or allow Photos, Videos, Music) |
| "The phone's owner has not allowed this" | On the phone: **More, Privacy**: turn on the allow-changes switch (create, rename, upload) or the allow-deleting switch |
| "Too many attempts" | The phone limits failed connections and simultaneous transfers; wait a minute |
| "The downloaded file did not match the phone's checksum, so it was discarded" | MrDeX never keeps a file that fails its SHA-256 check. Retry; if it repeats, the storage or cable may be failing |

## Windows

| What you see | What to do |
| --- | --- |
| SmartScreen "Windows protected your PC" | The build is not code-signed; see INSTALL.md before choosing *Run anyway* |
| "scrcpy is not available" or "files do not match the manifest" | Reinstall MrDeX; do not copy files into its `scrcpy` folder. Or choose your own scrcpy folder in Settings, Advanced (unverified) |
| The window disappeared | MrDeX is in the notification area (tray). Click its icon, or start MrDeX again |

## Getting help

Copy the report from **Diagnostics**, *Copy report for a bug report* (it hides the end of IP addresses, shortens long hexadecimal values and replaces your user-profile path, but **read it before posting**), and open an issue with the
steps you took, the phone model and Android version. Never post pairing codes, certificate files or `identity.bin`.
