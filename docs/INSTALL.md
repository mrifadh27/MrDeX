# Installation guide

## What you need

- A Windows 10 or 11 PC (64-bit) and an Android 10+ phone (Android 11+ for Desktop Mode and wireless pairing).
- A USB **data** cable (some cables only charge).
- About 5 minutes. No administrator rights, no account, no internet connection after you have the files.

## 1. Get the files and check them

From the GitHub release page download:

| File | Purpose |
| --- | --- |
| `MrDeX-Windows-Setup-vX.exe` | Windows installer (per-user) |
| `MrDeX-Windows-Portable-vX.zip` | Windows, no installation |
| `MrDeX-Android-vX.apk` | Phone companion |
| `SHA256SUMS.txt` | Checksums of every file |
| `MrDeX-vX.spdx.json` | Software bill of materials |

Check a file in PowerShell and compare the result with `SHA256SUMS.txt`:

```powershell
Get-FileHash .\MrDeX-Windows-Setup-vX.exe -Algorithm SHA256
```

If they differ, do not run the file. Note that a checksum proves the file is what the release published, not that the release is trustworthy;
the source is public so you can build it yourself.

> **If the release has no `MrDeX-Android-vX.apk` but has `-unsigned` and `-debug` APKs:** the maintainers did not have a signing key configured. The `-debug` APK
> installs and is meant for testing; the `-unsigned` one will not install until it is signed.

## 2. Windows

**Installer:** run the setup file. Windows SmartScreen will say "Windows protected your PC" because the file is not code-signed (signing certificates cost money and
this project does not have one yet). Choose **More info**, then **Run anyway**, only if the checksum matched. The installer asks for no administrator rights and installs into your user profile.

**Portable:** unzip anywhere (not into a protected folder such as Program Files) and run `MrDeX.exe`. Everything MrDeX stores goes into the `data` folder next to it
because the file `portable.flag` is present.

Your antivirus may inspect `adb.exe` and `scrcpy.exe`. If it blocks them, MrDeX will say that adb or scrcpy did not start. Do not turn off your antivirus; check the file
against the manifest (Diagnostics page) and ask your security software to allow the MrDeX folder only.

## 3. The phone

1. Install the APK. Android asks permission to install from the browser or file manager you used; allow it for this one install.
2. Open **MrDeX** on the phone and follow the first-run screens. Nothing starts until you press **Start** on the Home tab.
3. Turn on Developer options: **Settings, About phone, Version** (on some phones **Software information**), tap **Build number** seven times. Menu names differ slightly between makers.
4. In **Settings, System, Developer options** turn on **USB debugging**. For Wi-Fi also turn on **Wireless debugging**.

## 4. Connect

1. Plug the phone in. On the phone choose **File transfer** as the USB mode if it asks.
2. Open MrDeX on Windows, **Connect Device**. When the phone shows **Allow USB debugging?**, tick **Always allow from this computer** and tap **Allow**.
3. To use files and the app list, open the **Pair** tab in the phone app, then press **Pair this computer with the phone…** on Windows. Both screens show a six-digit code; if they are identical, confirm on both.
4. For Wi-Fi (Android 11+), on Connect Device use **Pair with a QR code** (scan it from the phone's Wireless debugging screen, *Pair device with QR code*) or **Pair with a six-digit code** (phone: *Pair device with pairing code*), then connect. MrDeX also finds the phone automatically when your network allows it, or you can type the address under **Connect to an address**.

## 5. Update

Install the newer setup over the old one (settings stay). The portable build: unzip the new version next to the old one and move the `data` folder across.

## 6. Uninstall

- **Windows installer:** Settings, Apps, MrDeX, Uninstall. It offers to delete your MrDeX data (settings, pairing keys, logs) in `%LOCALAPPDATA%\MrDeX`.
- **Windows portable:** close MrDeX, delete the folder.
- **Android:** optionally open MrDeX, **More, Privacy, Reset phone identity** (removes every pairing), then uninstall like any app. To remove the PC's access
  completely, also use Developer options, **Revoke USB debugging authorizations**.

## For maintainers: the scrcpy checksum

The repository deliberately ships `streaming/scrcpy.lock.json` with an **empty** `sha256`, because the archive could not be downloaded and hashed in the place where the repository
was prepared. Until you fill it in, `scripts/fetch-scrcpy.ps1` refuses to bundle anything, and a release build fails.

1. Run the **scrcpy checksum helper** workflow (Actions tab). It downloads the pinned archive and prints its SHA-256 in the job summary.
2. Open the upstream release page (https://github.com/Genymobile/scrcpy/releases) for exactly the version and file named in the lock file and compare. If upstream publishes a checksum, they must match; if not, decide whether you trust the download.
3. Put the value in `streaming/scrcpy.lock.json` and commit it in a reviewed change.
4. Read `THIRD_PARTY_NOTICES.md`, "Points a maintainer must settle before publishing a release", especially the adb redistribution question.

### Release steps

1. Update `CHANGELOG.md`.
2. Optional: add repository secrets for Android signing (`SECURITY.md` lists them). Without them the APK is unsigned.
3. Run the **Release** workflow once by hand (a dry run: builds, never publishes) and inspect the artifacts.
4. Tag and push: `git tag v1.0.0 && git push origin v1.0.0`. The workflow builds the APK, installer, portable ZIP, SBOM and checksums and creates the GitHub release. Versions with a hyphen (for example `1.0.0-rc.1`) and releases with an unsigned APK are marked as pre-releases.
5. Before announcing, run `tests/MANUAL_TEST_CHECKLIST.md` on a real phone and record the result in `docs/TEST_REPORT.md`.
