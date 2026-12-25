# Architecture

## The pieces

```
                         USB cable, or Wi-Fi (Wireless debugging)
 ┌──────────────────────────────┐   adb   ┌───────────────────────────────────────────┐
 │ MrDeX for Windows            │◄───────►│ Phone                                     │
 │  MrDeX.App  (WPF, MVVM)      │         │  adbd ── scrcpy-server (encodes screen)   │
 │  MrDeX.Core (logic, tested)  │ scrcpy  │                                           │
 │                              │◄───────►│  MrDeX Companion (foreground service)     │
 │  scrcpy.exe + adb.exe        │ video,  │   - device status, app list, icons        │
 │  (bundled, checksum-pinned)  │ input,  │   - files inside owner-chosen folders     │
 │                              │ audio   │   - pairing, trusted computers, sessions  │
 └──────────────────────────────┘         └───────────────────────────────────────────┘
        ▲   mutual TLS, pinned certificates, over `adb forward` (loopback on the phone)
        └──────────────────────────── companion protocol v1 ────────────────────────────┘
```

Two channels, on purpose:

1. **scrcpy over adb** carries the picture, sound, keyboard, mouse and virtual displays. MrDeX starts and stops scrcpy, builds its
   command line from validated settings (`ScrcpyArgs`), reads its log (`ScrcpyLog`) and reports what really happened. It does not
   reimplement streaming.
2. **The companion protocol** carries what scrcpy does not: app names and icons, file browsing and transfer, battery and temperature, and a way for the phone's owner to see and end each
   session. It is described in `shared/protocol/PROTOCOL.md`. It has no operation that runs commands or installs software.

APK installation and app uninstalling on the phone are done by `adb` (`adb install`, `pm uninstall`) from the Windows app, after a
confirmation dialog, because Android only lets the adb shell do that without root.

## Windows solution (`windows/`)

| Project | Contents | Depends on |
| --- | --- | --- |
| `MrDeX.Core` (net10.0) | Protocol codec, TLS identity and trust store, companion client, transfer engine with resume and SHA-256, adb client and parsers, scrcpy argument builder and session control, screen-off controller and guard, desktop-mode layouts, settings, diagnostics, app library | nothing but the .NET libraries |
| `MrDeX.App` (net10.0-windows, WPF) | Shell with 11 pages, view-models, launcher window, tray icon, converters, themes | Core, QRCoder |
| `MrDeX.Core.Tests` | xUnit tests, an in-process fake phone that speaks the real protocol over TLS | Core |

Rules that keep it testable: no UI types in Core; every process, file and network call goes through a small interface or a fake-able
class (`ProcessRunner`, `FakeRunner`, `FakePhone`); view-models get their dependencies from one `AppServices` object.

### Important behaviours

- **Bundled scrcpy** lives in `<app>\scrcpy\`. At startup MrDeX reads `VERSION` and checks every file against `MANIFEST.sha256`; a missing or mismatching file
  disables mirroring with an explanation instead of running an unverified binary. A folder the user chooses is used as is and labelled as unverified.
- **Screen-off** (`ScreenOffController`): on Android 15 and newer MrDeX turns the display off with `cmd display power-off 0` and records a pending restore in
  `screen-off-pending.json`; on older versions it restarts scrcpy with `--turn-screen-off`. Restoring sends power-on and `KEYCODE_WAKEUP`, and never unlocks.
  `ScreenOffGuard` turns the screen back on, after a warning, when the phone is not charging and is hot or low on battery (thresholds in Settings).
  The pending-restore file means a crash or unplug is repaired the next time the phone is seen.
- **Desktop Mode** uses scrcpy's virtual display (`--new-display`). *AppWindows* starts one scrcpy window per app; *Workspace* shows one display and starts
  apps on it with `am start --display`. It needs Android 11+. Whether an app can resize, or opens at all, depends on the phone maker. The
  taskbar shows what MrDeX started; it is not Android's own window manager.
- **Pairing**: the phone opens a pairing window, both sides show a six-digit short authentication string derived from both certificates, the phone owner taps *Allow*, and the
  phone stores the PC's certificate fingerprint (and the PC stores the phone's).
- **Files**: the companion offers *roots* the owner picked (Storage Access Framework folders, and, if allowed, Photos/Videos/Music through MediaStore). Downloads are
  written as `.mrdexpart` and renamed when the end-to-end SHA-256 matches; uploads are written as `<name>.mrdexpart` on the phone and renamed on completion.

## Android app (`android/`, package `com.mrdex.companion`)

Single-module Gradle project, Kotlin 2.2, Jetpack Compose with Material 3, coroutines and Flow. Main parts: `server/` (TLS server, pairing, request dispatch),
`security/` (Keystore identity, trusted computers, rate limiter, encrypted store), `files/` (SAF and MediaStore access, transfers), `apps/` (launcher-app catalogue),
`status/` (battery, temperature, display state), `service/` (foreground service) and `ui/` (screens). Permissions are listed in `docs/PRIVACY.md`.

## Toolchain pins

| Item | Version | Why |
| --- | --- | --- |
| .NET SDK / target | 10 (LTS) | Current long-term-support release when this was written |
| Android Gradle Plugin / Gradle / Kotlin | 8.13.2 / 8.14.3 / 2.2.21 | The combination the build files were written against; moving to AGP 9 is a deliberate follow-up |
| Compose BOM | 2025.12.01 | |
| compileSdk / targetSdk / minSdk | 36 / 36 / 29 | Android 10 and newer; Desktop Mode needs 11+ |
| JDK | 17 | |
| scrcpy | 5.1 | Pinned in `streaming/scrcpy.lock.json` |
| Inno Setup | 6.3 or newer | `x64compatible` architecture identifier |

Version numbers were chosen from what was known at writing time. If a CI run shows a pinned version does not exist, correct it and note the change in the changelog.

## What scrcpy integration can and cannot do

- scrcpy's behaviour on a particular phone (encoders, virtual displays, which apps accept a secondary display) is decided by Android and the phone maker. MrDeX reports scrcpy's own errors in plain words and lowers quality automatically; it
  cannot make an unsupported thing work.
- `--stay-awake` has no effect over Wi-Fi (scrcpy documents this); MrDeX says so in the interface.
- The `dumpsys` and `--list-encoders` output parsed by MrDeX can differ between Android builds. The parsers are covered by tests built from samples written from memory, not captured from devices, so unusual output may be misread; that is a listed risk in the test report.
- Secure windows (banking apps, DRM video, lock screen secure fields) stay black or silent. This is intended.

## Quality gates

| Gate | Where | Fails the build? |
| --- | --- | --- |
| Kotlin and C# compile | `android.yml`, `windows.yml` | yes |
| Unit tests (JUnit, xUnit) | same | yes |
| Android lint | `android.yml` | yes (`abortOnError`) |
| C# compiler and analyzer warnings | `windows.yml` | no, but all unique warnings are listed in the job summary |
| Protocol vectors up to date | `android.yml`, `release.yml` | yes |
| PowerShell scripts parse | `windows.yml` | yes |
| Actions pinned to SHAs | `security.yml` | yes |
| CodeQL (C#, Kotlin), secret scan, dependency review, SBOM | `security.yml` | CodeQL findings appear in the Security tab; secret scan and high-severity dependencies fail |
| Instrumented tests on an emulator | `emulator.yml` (nightly) | reports only; an emulator is not a phone |

The warning gate is deliberately not "warnings as errors": WPF and analyzer upgrades add warnings that should not block a release, but they must be read.

## Known interface limits

- In the dark theme, drop-down lists and context menus keep Windows' light look (WPF's built-in templates).
- Pinned apps ("favorites") appear as shortcuts in MrDeX's launcher, not as Windows `.lnk` files.
