# Changelog

All notable changes are recorded here. The format follows [Keep a Changelog](https://keepachangelog.com/), and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- First complete source tree of MrDeX: Windows app (WPF, .NET 10), Android companion (Kotlin, Jetpack Compose), the authenticated and
  encrypted companion protocol with shared test vectors, scrcpy integration (pinned, checksum-verified), installer and portable
  packaging scripts, and GitHub Actions workflows for build, test, security scanning and tagged releases.

### Known gaps

- Not yet compiled or run by the authors' tooling; the first CI run is the first build.
- No physical-device testing yet (see `docs/TEST_REPORT.md`).
- `streaming/scrcpy.lock.json` has no SHA-256 yet, so release packaging fails closed until a maintainer adds a verified value.
- Not implemented: notification sync, real Windows `.lnk` shortcuts, adb-only file backend, per-app profiles, global hotkeys, launcher docking, drag-out to Explorer.
