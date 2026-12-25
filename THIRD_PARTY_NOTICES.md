# Third-party notices

MrDeX is licensed under the Apache License 2.0 (see `LICENSE`). It uses, and in release builds ships with, the software below.
This file lists what the project knows. **It is not legal advice, and it has not been reviewed by a lawyer.** Maintainers must
check it against the actual contents of every release before publishing (see "Before you publish a release").

## Shipped inside the Windows packages

| Component | Used for | Licence | Source |
| --- | --- | --- | --- |
| scrcpy 5.1 (pinned in `streaming/scrcpy.lock.json`) | Screen mirroring, input, audio, virtual display | Apache-2.0 | https://github.com/Genymobile/scrcpy |
| scrcpy-server (inside the scrcpy archive) | Runs on the phone and encodes the screen | Apache-2.0 | same |
| adb (Android Debug Bridge, inside the scrcpy archive) | Talks to the phone over USB or Wi-Fi | Source: Apache-2.0 (AOSP). Binary: distributed by Google inside Android SDK Platform-Tools | https://developer.android.com/tools/releases/platform-tools |
| FFmpeg libraries (inside the scrcpy archive) | Video and audio decoding | LGPL-2.1-or-later for the shared libraries scrcpy builds use | https://ffmpeg.org |
| SDL (inside the scrcpy archive) | Window, rendering, input in the scrcpy window | zlib | https://libsdl.org |
| libusb (inside the scrcpy archive, if present) | USB access for scrcpy's AOA mode | LGPL-2.1-or-later | https://libusb.info |
| QRCoder 1.6.0 | QR code for wireless pairing | MIT | https://github.com/codebude/QRCoder |
| .NET 10 runtime and Windows Presentation Foundation | Runtime of the Windows app (published self-contained) | MIT | https://github.com/dotnet/runtime, https://github.com/dotnet/wpf |

The list of files inside the scrcpy archive is whatever upstream puts there; the bundle step copies the archive's own
licence files next to them and adds the Apache-2.0 text as `scrcpy/LICENSE-Apache-2.0.txt`. If the archive's contents differ from
this table, the archive wins and this file must be corrected.

## Shipped inside the Android APK

| Component | Licence |
| --- | --- |
| AndroidX (core-ktx, activity-compose, lifecycle) | Apache-2.0 |
| Jetpack Compose and Material 3 | Apache-2.0 |
| Kotlin standard library | Apache-2.0 |
| kotlinx.coroutines | Apache-2.0 |
| kotlinx.serialization | Apache-2.0 |

## Used only to build and test

JUnit 4 (EPL-1.0), xUnit (Apache-2.0), Microsoft.NET.Test.Sdk (MIT), Gradle (Apache-2.0), Android Gradle Plugin (Apache-2.0),
Inno Setup (Inno Setup licence, used to make the installer; its runtime stub is part of the installer), and the GitHub Actions
listed in `.github/workflows` (each pinned by commit; see their own licences).

## Points a maintainer must settle before publishing a release

1. **adb redistribution.** The adb source code is Apache-2.0, but Google distributes the ready-made `adb.exe` inside Android SDK
   Platform-Tools under the Android Software Development Kit License Agreement. scrcpy's own releases include adb, and MrDeX bundles
   that archive unchanged, but whether and how *you* may redistribute it is for you to confirm (ideally with counsel). If you decide not to
   ship it, build without bundling and let users point MrDeX at their own scrcpy folder (Settings, Advanced, "Use another folder…"); the
   program supports that.
2. **LGPL components.** FFmpeg and libusb are LGPL. They must stay replaceable DLLs, the LGPL text must travel with them, and the
   source offer (or a link to the exact source) must be kept. Do not statically link or repackage them.
3. **Checksum.** `streaming/scrcpy.lock.json` ships without a SHA-256. Fill it in only after comparing the value with the upstream
   release page (the "scrcpy checksum helper" workflow prints it).
4. **Trademarks.** Keep the notice at the top of `NOTICE`. Do not use Samsung's logos or artwork.
