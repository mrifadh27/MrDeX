# Compatibility

**Short version: no physical phone has been tested yet.** Everything below says what the design requires and what each claim rests on.

## Requirements

| | Minimum | Notes |
| --- | --- | --- |
| Windows | 10 (64-bit) or 11 | x64 only. Arm64 is not built |
| Android | 10 (API 29) | Mirroring and files. Desktop Mode (virtual display) needs Android 11 (API 30) |
| Phone settings | Developer options with USB debugging; Wireless debugging for Wi-Fi (Android 11+) | Wireless pairing by code or QR needs Android 11+ |
| Network (Wi-Fi mode) | Phone and PC on the same network that lets devices talk to each other | Guest networks and some routers isolate devices; mDNS discovery may be blocked |

## Support matrix

Status words mean exactly this: **Tested** = a person ran it on that hardware and recorded the result in `docs/TEST_REPORT.md`. **Not tested** = nobody has.

| Platform | Status | Evidence |
| --- | --- | --- |
| OnePlus 13, OxygenOS (Android 15/16) | **Not tested** | Priority target. Needs a person with the phone; use `tests/MANUAL_TEST_CHECKLIST.md` |
| Other OnePlus, Pixel, Samsung, Xiaomi and similar | **Not tested** | |
| Android 14, 15, 16 on a physical phone | **Not tested** | |
| Android emulator (API 34, 35) | **Not tested** | `emulator.yml` is set up to run it, but has not run |
| Windows 10 / 11 x64 | **Not tested** | CI uses a Windows Server runner; that is not a desktop session with a phone attached |

## Things that are expected to vary by phone

These come from how Android and the phone makers work, not from MrDeX:

- **Custom ROMs** can add an extra Developer-options switch that must be on before the phone accepts touch or keyboard input from the PC (Xiaomi's "USB debugging (Security settings)" is the well-known example). Whether OxygenOS has one has not been checked. If the picture shows but clicks do nothing, look through Developer options.
- **Virtual displays**: some makers limit which apps may start on a secondary display, or ignore requested sizes. An app that will not open in Desktop Mode usually still works in normal mirroring.
- **Video encoders**: devices differ in H.265 support and in maximum resolution and frame rate. MrDeX lowers quality on failure and shows the quality it actually got.
- **Battery optimisation** can stop the companion service in the background. Allow MrDeX to run unrestricted if the service disappears. Android 14 and newer show a notification for the service by design.
- **Screen-off**: Android 15+ uses a system command for the display; on older versions scrcpy's own option is used. Behaviour with fingerprint-on-display sensors and "always-on display" differs per phone.
- **Audio forwarding** needs Android 11 or newer in scrcpy.
- **Photos, videos and music** access needs the media permissions on the phone; on Android 14 and newer the owner may grant only selected photos.

## Reporting a result

Please open an issue titled "Device report: <model>" with:

```
Phone model and codename:
Android version and ROM (for example OxygenOS 16 / Android 16):
Windows version:
MrDeX version (About page):
Connection: USB / Wi-Fi
Quality preset and codec tried:
Worked: mirroring / touch / keyboard / audio / Desktop Mode / screen-off / files / apps
Did not work (what you did, what happened, Diagnostics report copied from the app):
```

Failures are as useful as successes.
