# Test report

**Read this as an honest inventory, not a certificate.** It records what was actually run, what was not, and why.

## How results are labelled

| Label | Meaning |
| --- | --- |
| **Passed** | Someone ran it and it succeeded. The command and result are shown |
| **Failed** | It ran and did not succeed |
| **Blocked** | It could not be run in the place the repository was prepared because a required tool or device was missing (reason given) |
| **Not Tested** | Nobody has run it |

Report date: 2026-12-25. Environment where the source was prepared: a Linux sandbox with Java 21, Node 22, Python 3.13 and git, **without** the .NET SDK, Android SDK, Gradle,
a Windows machine, an Android emulator or a phone, and with package registries (NuGet, Maven) and Google's download hosts blocked.

## 1. Checks that were run

| Check | Command | Result |
| --- | --- | --- |
| Protocol test vectors regenerate identically | `python3 shared/protocol/gen_vectors.py --check` | **Passed** (re-run at the end of preparation, see section 5) |
| Kotlin and Android XML files parse | tree-sitter parse of every `.kt`, XML well-formedness, import check | **Passed**: see section 5 for the final counts. This is syntax only |
| C# files parse | tree-sitter parse of every `.cs` | **Passed**: see section 5. Syntax only; it does not type-check |
| XAML is well formed; bindings, resources and handlers resolve | custom script: names exist, static resources exist, event handlers exist in code-behind, no duplicate `x:Name` | **Passed**: see section 5. A deliberately broken sample was reported (5 problems), so the checker can fail |
| View bindings exist on their view-model | custom script (negative test: a renamed property was caught) | **Passed** |
| Service member cross-references exist | custom script (`S.<Service>.<Member>` against public members) | **Passed** |
| GitHub workflow YAML parses | `python3 -c "yaml.safe_load(...)"` for all workflows and `dependabot.yml` | **Passed** |
| Every `uses:` is a full-SHA pin matching the upstream tag | `python3 scripts/verify-action-pins.py --remote` | **Passed** (46 references; the first run caught one mistyped SHA, which was fixed) |
| Action input names exist in the pinned versions | read each action's `action.yml` at the pinned commit | **Passed** (every input used is declared) |
| `scrcpy.lock.json` is valid JSON | `json.load` | **Passed** |

None of these checks compile or execute project code. They find typos and broken references; they do not prove the program works.

## 2. Automated test suites (written, not run)

| Suite | Size | What it covers | Status |
| --- | --- | --- | --- |
| `windows/tests/MrDeX.Core.Tests` (xUnit) | 200 `[Fact]` + 23 `[Theory]` (116 `[InlineData]` rows) | Protocol codec and shared vectors, TLS pairing and pinning, companion client against an in-process fake phone, transfer engine (hash, resume, conflicts), adb parsers and client, scrcpy argument builder and log parser, screen-off controller and guard, settings, diagnostics and sanitiser, app library, session and connector | **Blocked**: no .NET SDK. CI (`windows.yml`) runs them |
| `android/app/src/test` (JUnit) | 35 tests | Protocol vectors, message encoding, log sanitiser, rate limiter | **Blocked**: no Gradle or Android SDK. CI (`android.yml`) runs them |
| `android/app/src/androidTest` | 5 tests | Keystore TLS identity, onboarding UI | **Blocked**: needs an emulator or phone. `emulator.yml` is configured to run it nightly |
| Android lint | `lintDebug` | | **Blocked**: runs in CI |
| CodeQL, secret scan, dependency review, SBOM | `security.yml` | | **Blocked**: runs in CI |

Known risks that only a real run can settle are listed in section 4.

## 3. The 14 acceptance scenarios

| # | Scenario | Status | Why / what is needed |
| --- | --- | --- | --- |
| 1 | Install the Windows EXE on a clean Windows computer | **Blocked** | The installer has not been built (no Inno Setup, no Windows, scrcpy checksum empty). Needs a release build and a clean Windows VM |
| 2 | Install the Android APK on a supported phone | **Blocked** | The APK has not been built (no Android SDK). Needs CI build and a phone |
| 3 | Authorised USB connection | **Blocked** | No phone, no adb |
| 4 | Authorised wireless connection | **Blocked** | No phone; QR and pairing-code flows are unverified on hardware |
| 5 | Mirror the Android screen | **Blocked** | No phone, no scrcpy |
| 6 | Control apps with keyboard and mouse | **Blocked** | No phone |
| 7 | Independent virtual display on a compatible device | **Blocked** | No phone; behaviour on OxygenOS unknown |
| 8 | Launch an app in Desktop Mode | **Blocked** | No phone |
| 9 | Turn off the physical screen while a session continues | **Blocked** | No phone; the Android 15+ display-power command and the older scrcpy option are unverified on hardware |
| 10 | Transfer files both ways and verify hashes | **Blocked** | No phone. The transfer engine's hash and resume logic has unit tests against the fake phone, **not yet run** |
| 11 | Recover from a network disconnection | **Blocked** | Reconnect logic has unit tests (not run); real network loss is untested |
| 12 | Disconnect and restore temporary device settings | **Blocked** | Restore logic has unit tests (not run); needs a phone to see the display come back |
| 13 | Unauthorised computers cannot open companion sessions | **Blocked** | No phone. The pinning and "untrusted" paths have unit tests (not run) |
| 14 | Uninstall both applications cleanly | **Blocked** | Nothing has been built or installed yet |

No scenario is **Passed**. No result here comes from a physical device, and none comes from an emulator.

## 4. Risks that are specifically unverified

- Nothing has been compiled. Expect a first round of compile errors and warnings; fix them from the CI log.
- Android Keystore EC key used as the TLS client/server identity through the platform TLS stack (Conscrypt); behaviour differs across versions and makers.
- Windows SChannel client-authentication with a user-key-set certificate; TLS 1.3 vs 1.2 negotiation between the test fake and Windows.
- AGP 8.13 DSL details, Gradle wrapper jar provenance (it must pass `validate-wrappers` in CI), lint with `abortOnError`.
- `Microsoft.NET.Test.Sdk` 17.14.1 was chosen from memory, not confirmed against NuGet.
- scrcpy 5.1: archive contents and checksum not verified; option names were confirmed from documentation, behaviour was not. The output formats of `dumpsys display|battery|power` and `scrcpy --list-encoders`
  are parsed from samples written from memory.
- QR pairing payload (`WIFI:T:ADB;S:...;P:...;;`) and the 6-digit password; `adb disconnect` for mDNS-style serials.
- WPF markup: converters via `x:Static`, `ContextMenu` bindings through `PlacementTarget.Tag`, `StartupObject` together with the generated `Main`, DPI manifest value.
- Dark theme: drop-down lists and context menus keep Windows' light look.
- Timing-based queue tests and `Fact(Timeout=...)` may be flaky on slow runners.
- Inno Setup `x64compatible` requires version 6.3 or newer.
- Antivirus and SmartScreen reactions to unsigned `adb.exe`, `scrcpy.exe` and the installer.

## 5. Final static-check output

The output of the last run before delivery is saved, copied from the terminal, in [STATIC_CHECKS.txt](STATIC_CHECKS.txt). Summary: 54 Kotlin and 9 Android XML files parse; 87 C# files parse;
19 XAML files, 13 views and all service cross-references resolve; vectors are current; 46 action pins match upstream; 7 YAML files and 3 JSON files parse. All of that is syntax and consistency,
not compilation. The PowerShell scripts (`scripts/*.ps1`), the Inno Setup script and `MrDeX.sln` could not be checked at all here; `windows.yml` parses the PowerShell scripts on a Windows runner.

## 6. Physical device results

None yet. Add rows here, one per phone, after running `tests/MANUAL_TEST_CHECKLIST.md`:

| Date | Phone / OS | Windows | MrDeX version | Passed | Failed | Blocked | Notes |
| --- | --- | --- | --- | --- | --- | --- | --- |
| | | | | | | | |
