# Security policy

## Reporting a vulnerability

Please report security problems **privately**, not in a public issue. Use GitHub's "Report a vulnerability" button on the
repository's Security tab (private vulnerability reporting). Include the version, what you did, what you expected and what happened.
You do not need a working exploit to report a weakness.

This is a volunteer project. Reports are read as soon as a maintainer can, and there is no guaranteed response time.

## Supported versions

Only the latest release receives fixes.

## Security model in one page

MrDeX gives a computer control of a phone, so the design assumes someone will try to misuse that.

- **Nothing leaves your network.** There is no account, no cloud service, no analytics, no telemetry, no advertising, no crash
  upload. MrDeX never needs the internet while it runs (the Windows build step downloads scrcpy once, with a pinned checksum).
- **The owner stays in control.** The phone shows a persistent notification while the companion service runs. Its Home tab lists
  every connected computer with a **Disconnect** button for each, plus **Disconnect all** and **Stop and disconnect everything**.
  Pairing needs a code comparison on both screens, and the phone user taps *Allow*. Mirroring itself uses Android's own USB/Wireless-debugging
  authorisation, which MrDeX neither bypasses nor weakens.
- **The companion channel is authenticated and encrypted.** Mutual TLS with self-signed per-device ECDSA P-256 certificates, pinned by
  SHA-256 fingerprint after a one-time pairing with a short-authentication-string comparison. The phone's key is held by the
  Android Keystore; the PC's key is protected with Windows DPAPI for the current user. Details: `shared/protocol/PROTOCOL.md`.
- **Loopback by default.** The phone's companion port listens on `127.0.0.1` and is reached through `adb forward` over USB. It listens on Wi-Fi
  only when the owner switches that on, and even then an unpaired computer can do nothing but start pairing, which the phone user must approve.
  ADB's TCP/IP mode is never opened to the internet and MrDeX never sets up port forwarding on a router.
- **The protocol has no shell, install or execute operation.** The only things it can do are listed in the protocol document:
  device status, app list and icons, and file operations inside the folders the owner has chosen. Paths are validated on both
  sides: `..`, absolute paths, backslashes, control characters and text-direction override characters are refused. The phone never joins a
  received path into a filesystem path; it looks each segment up inside the folder the owner granted. File names received from the phone are
  sanitised again before the Windows app writes anything.
- **No bypassing.** MrDeX does not unlock the phone, defeat PIN or biometrics, or capture content that apps mark as secure (DRM or
  `FLAG_SECURE` windows stay black or silent). The screen-off feature turns the *display* off; the phone's lock still applies when it is on again.
- **Destructive actions ask first.** Installing or uninstalling an app, deleting files, overwriting files and ending a running
  session each need a confirmation in the Windows app. Uninstalling is limited to non-system apps.
- **Clipboard sync is a setting that is off by default** (text only). Keystrokes, clipboard contents, file contents and pairing codes are never logged.
  Every log line is sanitised before it is stored or shown: the last part of IPv4 addresses is hidden, long hexadecimal strings (such as certificate
  fingerprints) are shortened, and on Windows the user-profile path is replaced. That reduces what a shared log reveals; it does not guarantee
  a log contains nothing personal, so read it before you post it.
- **Supply chain.** GitHub Actions are pinned to full commit SHAs and verified weekly (`scripts/verify-action-pins.py`);
  Dependabot proposes updates; CodeQL, a secret scanner and dependency review run in CI; releases carry SHA-256 sums and an SBOM.
  The bundled scrcpy archive is verified against a checksum in `streaming/scrcpy.lock.json` and the installed files against a
  manifest every time MrDeX starts.

## Known limits (stated honestly)

- This project has **not had an independent security audit.** The code was written with security in mind and has tests, but that
  is not proof.
- Release builds are **not code-signed by default**, so Windows SmartScreen warns on first run. Verify downloads against `SHA256SUMS.txt`.
- Anyone who can touch an unlocked phone and approve USB debugging, or who has your PC user account (and so your DPAPI-protected key), can pair a computer. That is
  true of every ADB-based tool.
- Windows 10's TLS stack does not offer TLS 1.3, so TLS 1.2 stays enabled for the companion channel.
- scrcpy and adb are separate programs with their own security histories; MrDeX only pins and verifies the version it ships.

## Secrets and signing keys

Never commit signing keys, passwords or tokens. `.gitignore` excludes keystores. The release workflow reads these **repository secrets**
and nothing else:

| Secret | Purpose |
| --- | --- |
| `MRDEX_KEYSTORE_BASE64` | Android release keystore, base64 encoded |
| `MRDEX_KEYSTORE_PASSWORD`, `MRDEX_KEY_ALIAS`, `MRDEX_KEY_PASSWORD` | Its passwords and key alias |
| `GITLEAKS_LICENSE` | Only if the repository belongs to an organisation (the secret scanner action needs a free licence key there) |

Without the keystore secret the release APK is built **unsigned** and labelled as such. If a key is ever exposed, revoke it, rotate it
and publish a new release signed with a new key; apps signed with the old key cannot be upgraded in place.
