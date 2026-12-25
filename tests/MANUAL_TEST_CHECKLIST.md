# Manual test checklist (real devices)

Run this on a **physical phone** and a real Windows 10/11 PC with a release or CI build. Write **Passed / Failed / Blocked / Not Tested** next to every line and copy
the totals into `docs/TEST_REPORT.md`, section 6. An emulator result must not be reported as phone compatibility.

Record first: phone model and codename ____ · Android/ROM version ____ · Windows version ____ · MrDeX version ____ · cable and port ____ · Wi-Fi network (band, guest or not) ____

## A. Installation (scenarios 1, 2, 14)

- [ ] A1 Verify `SHA256SUMS.txt` against the downloaded files
- [ ] A2 Install the Windows setup on a clean user account; no administrator prompt appears; Start menu entry works; SmartScreen behaviour noted
- [ ] A3 Unzip the portable build; `MrDeX.exe` starts; settings land in the `data` folder, nothing in `%LOCALAPPDATA%\MrDeX`
- [ ] A4 Install the APK; first-run screens appear; no permission is requested before a feature needs it
- [ ] A5 Diagnostics, Run checks: adb, scrcpy (manifest verified) and identity are green
- [ ] A6 Uninstall the Windows app: offered data deletion works; Start menu entry gone
- [ ] A7 Uninstall the Android app; Windows keeps listing the phone as trusted until you forget it there (expected), and reconnecting after reinstall asks for pairing again

## B. Connection (scenarios 3, 4, 11, 13)

- [ ] B1 USB: unauthorised phone shows the "approve on the phone" guidance; after Allow it becomes ready
- [ ] B2 USB: unplug and replug; MrDeX notices and reconnects
- [ ] B3 Two phones at once: the chosen one is used
- [ ] B4 Wireless: pair with the six-digit code, connect with the address
- [ ] B5 Wireless: pair with the QR code
- [ ] B6 Wireless: automatic discovery lists the phone (note if the network blocks mDNS)
- [ ] B7 Wireless: switch Wi-Fi off and on during a session; MrDeX reports the loss and recovers or says what to do
- [ ] B8 Companion pairing: the six-digit codes match; declining on the phone is reported on Windows
- [ ] B9 A second computer (or a changed identity) that is not paired cannot read files or the app list; the phone does not list it as connected
- [ ] B10 Phone **Disconnect** ends that session at once; **Stop and disconnect everything** ends all; Windows shows a clear message

## C. Mirroring and input (scenarios 5, 6)

- [ ] C1 Each preset starts; the page shows the quality actually achieved (note when it differs from the preset)
- [ ] C2 H.264 and H.265 (where supported) work; an unsupported choice is not shown as active
- [ ] C3 Mouse click, drag and scroll; keyboard typing (SDK mode); note any Developer-options switch needed
- [ ] C4 Audio plays on the PC (Android 11+); silent apps are reported, not faked
- [ ] C5 Screenshot saves to Pictures\MrDeX\Screenshots; recording saves to Videos\MrDeX and plays
- [ ] C6 A secure screen (banking app or DRM video) stays black or silent
- [ ] C7 Clipboard sync off: nothing is shared; on: text is shared both ways
- [ ] C8 Stop mirroring: the phone returns to normal; "stay awake" is undone

## D. Desktop Mode (scenarios 7, 8)

- [ ] D1 Start on Android 11+; a separate display appears at the chosen size
- [ ] D2 Launcher opens; search finds an app; pinned apps appear on the desktop and taskbar
- [ ] D3 An app launches on the virtual display and shows as running in the taskbar
- [ ] D4 Switch, minimise, close work where the phone allows; where it does not, the interface says so
- [ ] D5 The phone's own screen is not changed by what happens on the virtual display
- [ ] D6 Both layouts (AppWindows, Workspace) tried; results noted
- [ ] D7 On Android 10 the feature is disabled with a clear reason

## E. Screen-off (scenarios 9, 12)

- [ ] E1 Screen off while mirroring continues; screen on again restores it
- [ ] E2 Unplug the cable while off, press the power button: the screen comes on; reconnect: MrDeX reports it had left the screen off
- [ ] E3 Crash or kill MrDeX while off; start it again; the phone's screen is turned on when the phone is seen
- [ ] E4 Locked phone: waking the screen shows the lock screen (MrDeX never unlocks)
- [ ] E5 Battery below the threshold (not charging) or a warm phone: warning first, then the screen turns on
- [ ] E6 Display state shown by "Check screen" matches reality (display / lock / sleep reported separately)

## F. Apps (scenario 8)

- [ ] F1 App list shows names and icons; search, categories, favourites and recents work
- [ ] F2 Open in Desktop Mode and on the phone screen
- [ ] F3 Install an APK: a confirmation appears first; cancel installs nothing
- [ ] F4 Uninstall a user app: confirmation first; system apps cannot be uninstalled from MrDeX

## G. Files and transfers (scenario 10)

- [ ] G1 Browse a shared folder; sort; search; thumbnails
- [ ] G2 Download a large file; the SHA-256 of the result equals the phone's (compare with `Get-FileHash` and a hash on the phone)
- [ ] G3 Upload a file and a folder; check them on the phone
- [ ] G4 Pull the cable in the middle of a transfer; reconnect; the transfer resumes or can be retried; no corrupt final file
- [ ] G5 Name clash: each choice (replace, keep both, cancel) behaves as labelled
- [ ] G6 Delete asks for confirmation, and the phone's "allow deleting" switch is honoured
- [ ] G7 Drag and drop onto the file list uploads
- [ ] G8 Names with spaces, accents, very long names and `..` or `\` attempts are handled or refused

## H. Security and privacy

- [ ] H1 With a network capture tool, no traffic leaves the LAN except what you started
- [ ] H2 The phone's notification is visible whenever the companion runs
- [ ] H3 "Reset identity" on either side forces re-pairing
- [ ] H4 Diagnostics log and report contain no pairing codes, clipboard text, file names or full IP addresses
- [ ] H5 Permissions screen on the phone lists only what the privacy document says

## I. Performance (record numbers, not impressions)

- [ ] I1 Latency and frame rate for each preset over USB and over Wi-Fi: ____
- [ ] I2 PC CPU use while mirroring (Task Manager): ____
- [ ] I3 Phone battery drain per 10 minutes while mirroring and while screen-off: ____
- [ ] I4 Phone temperature after 20 minutes at Ultra: ____
