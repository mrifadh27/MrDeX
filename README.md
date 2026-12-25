# MrDeX

**Use your Android phone from your Windows PC, with a desktop-style experience: mirror the screen, open phone apps in their own
windows, switch the phone's screen off while you keep working, and move files in both directions.** Free and open source
(Apache-2.0). No account, no cloud, no ads, no telemetry.

MrDeX is two programs that work together:

| Program | What it is | Where it lives |
| --- | --- | --- |
| **MrDeX for Windows** | The app you work in: connection, mirroring, Desktop Mode, apps, files, transfers | `windows/` (C#, .NET 10, WPF) |
| **MrDeX Companion for Android** | Small helper on the phone: device status, app list and icons, file access, with a visible notification and a Disconnect button | `android/` (Kotlin, Jetpack Compose) |

The screen, keyboard, mouse and audio are carried by [scrcpy](https://github.com/Genymobile/scrcpy) (Apache-2.0), pinned to one
verified version. The phone does the video encoding; the PC only decodes and displays.

> MrDeX is independent software. It is not made by, endorsed by or affiliated with Samsung. "DeX" is a Samsung trademark; the name only
> says what the program is like.

## Project status: read this first

This repository was prepared in an environment that had **no .NET SDK, no Android SDK, no phone and no Windows machine**. So:

- The code has been checked statically (syntax parsing of every Kotlin, C# and XAML file, binding and cross-reference checks, shared
  protocol test vectors, YAML validation of the workflows). **It has not yet been compiled, unit-tested or run.** The first real build is the
  GitHub Actions run; fix whatever it reports.
- **Nothing has been tested on a physical phone**, including the OnePlus 13 / OxygenOS target. Emulator results, when you have them, do not
  count as device compatibility.
- The scrcpy download checksum is **not filled in** (`streaming/scrcpy.lock.json`), so release builds fail closed until a maintainer verifies and adds it.
- Release builds are not code-signed unless you add your own signing secrets.

The honest per-scenario record is in [docs/TEST_REPORT.md](docs/TEST_REPORT.md). Nothing in this README means "tested" unless that report says so.

## What it does

- **Connect** over USB, or over Wi-Fi with Android's Wireless-debugging pairing code, a QR code, automatic discovery, or a typed IP:port.
  Several phones can be attached at once; MrDeX tells you when the phone needs you to approve USB debugging.
- **Mirror** with presets (Battery Saver 720p30, Balanced 1080p60, High Quality up to 1440p, Ultra at the phone's limit), H.264 or H.265, audio,
  screenshots and recording. A setting the phone cannot do is never shown as active.
- **Desktop Mode** opens phone apps on a *separate virtual display* at a size you choose, with a launcher, taskbar, app search, pinned apps and wallpaper.
  Apps there are real phone apps shown through scrcpy; MrDeX does not pretend they are Windows programs. Needs Android 11 or newer.
- **Screen-off mode** turns the phone's display off while mirroring continues, restores it when you stop or reconnect, and watches battery and
  temperature. It never bypasses the lock screen.
- **Applications**: icons and names, search, categories, favorites, recents, open in Desktop Mode or on the phone, optional confirmed APK install and confirmed uninstall of non-system apps.
- **Files**: browse, search, sort, thumbnails, download and upload (files and folders), drag and drop, copy, move, rename, confirmed delete, progress with speed
  and ETA, cancel and retry, conflict choices, SHA-256 verification of downloads.
- **Transfers**, **Settings**, **Security and Privacy** (trusted phones, forget, reset identity), **Diagnostics** (checks, log, report you can copy) and **About**.

What is deliberately not there yet (also listed in the app's About page): notification sync, real Windows `.lnk` shortcuts for pinned apps,
file access without the companion app, per-app profiles, global hotkeys, docking the launcher as a screen-edge toolbar, dragging files out of MrDeX into Explorer.

## Install

See [docs/INSTALL.md](docs/INSTALL.md). In short:

1. Windows 10 or 11, 64-bit: run `MrDeX-Windows-Setup-vX.exe` (per-user, no administrator rights) or unzip `MrDeX-Windows-Portable-vX.zip`.
2. Android 10 or newer: install `MrDeX-Android-vX.apk` and open it once.
3. On the phone turn on **Developer options, USB debugging** (and **Wireless debugging** for Wi-Fi), connect, and follow **Connect device**.

Check every download against `SHA256SUMS.txt`. The Windows files are unsigned, so SmartScreen will warn you the first time.

## Build from source

Windows app (needs the .NET 10 SDK on Windows):

```powershell
dotnet test windows/MrDeX.sln -c Release
./scripts/publish-windows.ps1 -Version 1.0.0 -SkipScrcpy -SkipInstaller   # app + portable ZIP, without scrcpy
```

A full package needs scrcpy: put a verified SHA-256 into `streaming/scrcpy.lock.json` first (docs/INSTALL.md, "For maintainers"), then run the script
without `-SkipScrcpy` (add Inno Setup 6 for the installer).

Android app (needs JDK 17 and the Android SDK, platform 36):

```bash
cd android
./gradlew testDebugUnitTest lintDebug assembleDebug
```

CI does all of this on every push; releases are built by tagging `vX.Y.Z` (see `.github/workflows/release.yml`).

## Repository map

```
android/     Companion app (Kotlin, Compose, Material 3, Gradle Kotlin DSL)
windows/     Windows app: MrDeX.Core (logic, no UI), MrDeX.App (WPF), tests
shared/      Companion protocol: PROTOCOL.md, JSON schema, test vectors used by both sides
streaming/   scrcpy version pin and checksum (the binaries are fetched at build time, not stored here)
installer/   Inno Setup script (per-user installer)
scripts/     fetch-scrcpy, publish-windows, verify-action-pins
tests/       Manual test checklist for real devices
docs/        Architecture, compatibility, install, troubleshooting, privacy, test report
.github/     CI, security scanning, release workflows
```

## Documents

[Architecture](docs/ARCHITECTURE.md) · [Compatibility](docs/COMPATIBILITY.md) · [Install](docs/INSTALL.md) · [Troubleshooting](docs/TROUBLESHOOTING.md) ·
[Privacy](docs/PRIVACY.md) · [Test report](docs/TEST_REPORT.md) · [Manual checklist](tests/MANUAL_TEST_CHECKLIST.md) ·
[Protocol](shared/protocol/PROTOCOL.md) · [Security policy](SECURITY.md) · [Contributing](CONTRIBUTING.md) · [Changelog](CHANGELOG.md) ·
[Third-party notices](THIRD_PARTY_NOTICES.md)

## Licence

Apache License 2.0, see [LICENSE](LICENSE) and [NOTICE](NOTICE). scrcpy, adb, FFmpeg, SDL and the other bundled components keep their own
licences, listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
