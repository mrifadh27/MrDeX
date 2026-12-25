# Contributing to MrDeX

Thanks for helping. This project's rule is simple: **say only what you have verified.** A feature that has not been run on a real phone is
"not tested", not "working".

## Before you start

- Look through the open issues. For anything bigger than a small fix, open an issue first so the approach can be agreed.
- Security problems go through the private process in [SECURITY.md](SECURITY.md), never a public issue.
- By contributing you agree your work is licensed under Apache-2.0, the project's licence.

## Setting up

| Part | Needs |
| --- | --- |
| Windows app | Windows 10/11, .NET 10 SDK, Visual Studio 2022 17.14+ or `dotnet` CLI |
| Android app | JDK 17, Android SDK platform 36 and build-tools 36.0.0, or Android Studio |
| Protocol vectors | Python 3 (`python3 shared/protocol/gen_vectors.py --check`) |
| Workflows | Python 3 with `pyyaml` (optional) |

## What a good change looks like

1. **Small and focused**, with a clear reason.
2. **Tests.** Logic goes in `MrDeX.Core` (no UI references) so it can be tested; add xUnit tests in `windows/tests`. On Android add JUnit tests in `app/src/test`.
3. **Protocol changes** (`shared/protocol`) must update `PROTOCOL.md`, the JSON schema, `gen_vectors.py` *and* both implementations, and regenerate
   `test-vectors.json`. CI fails if the committed vectors are stale. Never add an operation that runs a shell command or installs software.
4. **Security and privacy rules are not negotiable:** no telemetry, no ads, no new network destinations, no extra Android permission unless a visible,
   opt-in feature needs it (explain it in the pull request and in `docs/PRIVACY.md`), no logging of keystrokes, clipboard contents or pairing codes, and no
   bypassing of the lock screen, DRM or secure windows.
5. **Honest UI.** Do not add a button that does nothing, or a setting that is shown as active when it is not. If something is limited by Android, say so in the interface.
6. **Docs.** Update the relevant document, and `CHANGELOG.md` under "Unreleased".

## Workflows and dependencies

- Every `uses:` in `.github/workflows` is pinned to a full commit SHA with a `# vX.Y.Z` comment. To add or update one, resolve the tag to its commit
  (`git ls-remote https://github.com/OWNER/REPO 'refs/tags/vX.Y.Z*'`, using the line ending in `^{}` if there is one) and run
  `python3 scripts/verify-action-pins.py --remote`.
- Dependabot opens update pull requests. Read the release notes before merging; do not merge a bump just because the build is green.
- Changing the bundled scrcpy version means: edit `streaming/scrcpy.lock.json`, clear `sha256`, verify and fill it as described in `docs/INSTALL.md`, then run the manual checklist on a real phone.

## Reporting device results

Compatibility reports are the most valuable contribution. Use the template in `docs/COMPATIBILITY.md`: phone model, Android/OS version,
connection type, MrDeX version, what you tried, and what happened. Report failures too.

## Commit messages

Imperative mood, one logical change per commit, and mention the issue number if there is one.
