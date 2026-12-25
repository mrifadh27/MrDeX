# Privacy

MrDeX is designed to work only between your phone and your computer.

## What MrDeX does not do

- no account, sign-in or registration
- no analytics, telemetry, crash reporting or advertising, in either program
- no connection to any server of the MrDeX project or anyone else; neither program needs the internet to work
- no reading of SMS, contacts, call log, microphone, camera, location or accessibility services, and no notification access
- no logging of keystrokes, clipboard contents, file contents or pairing codes

scrcpy and adb are separate programs bundled with MrDeX. This project has not audited them; they talk to your phone, and the project knows of no other network use.
The Windows build downloads scrcpy once, when the package is made, not when you use the program.

## What the Android app can do, and the permissions it asks for

| Permission | Why | When |
| --- | --- | --- |
| Network (`INTERNET`, `ACCESS_NETWORK_STATE`) | Android requires it to listen for the paired computer, even on the local connection. The app makes no outgoing requests to the internet | Always declared |
| Foreground service (`FOREGROUND_SERVICE`, special use) and Notifications | Keeps the companion running with a visible notification so you can see and end it | While the service runs |
| Photos, videos, audio (`READ_MEDIA_*`, `READ_EXTERNAL_STORAGE` up to Android 12) | Lets the computer browse your media | **Only requested** if you turn on Photos, Videos or Music in File access |
| Folder access (Storage Access Framework) | Lets the computer browse the folders you picked | Only folders you choose; you can remove them |
| List of launcher apps | Shows app names and icons on the PC. `QUERY_ALL_PACKAGES` is deliberately **not** requested; only apps with a launcher icon are visible to MrDeX | Needed for the app list |

The phone also has switches under **More, Privacy**: allow connections over Wi-Fi (off by default; otherwise loopback only, reached over USB), ask me before each computer
connects (off by default, because pairing already needs your approval), allow changes such as upload, rename, new folder (on by default), allow deleting files (off by default).

## What is stored, and where

**On the phone** (app-private storage, excluded from Android backup): a private key in the Android Keystore, the fingerprints of the computers you paired, the folders you chose to share, the switches above and a short diagnostic log in memory.

**On the PC** (`%LOCALAPPDATA%\MrDeX`, or the `data` folder in the portable build): `settings.json` (your preferences), `trusted-phones.json` (fingerprints of paired phones), `identity.bin` (the PC's private key,
encrypted with Windows DPAPI for your user), `logs\mrdex.log` (rotating, sanitised), and a small file while the phone's screen is left off. Screenshots go to Pictures\MrDeX\Screenshots and recordings to Videos\MrDeX when you ask for them; downloads go to the folder you chose.

## What travels over the network

- **Companion channel:** TLS with certificates that both sides pin. Nobody else on your Wi-Fi can read or change it.
- **Mirroring, input, audio:** through adb. Wireless debugging (Android 11 and newer) is authenticated and encrypted by Android. MrDeX does not turn on the older unencrypted `adb tcpip` mode.
- Nothing is sent outside your local network. MrDeX does not open ports on your router.

## Your controls

- Phone: **Disconnect**, **Disconnect all**, **Stop and disconnect everything** (Home tab), remove a computer (Computers tab), shared folders (Files tab), **Reset phone identity** (More, Privacy).
- PC: **End all sessions** (status bar and tray icon), **Security and Privacy** page (forget a phone, **Forget all phones…**, **Reset identity…**), uninstall with data deletion.
- Seeing what is running: the phone's notification and the Home tab; the PC's status bar and tray tooltip.

## Content protected by apps

Apps may mark windows as secure (banking, DRM video). MrDeX does not try to capture them, and it does not bypass the lock screen, PIN or biometrics.
