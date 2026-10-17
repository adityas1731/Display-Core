# Remote Control — Windows accent synchronization

Implemented locally on 2026-10-10. Uncommitted and unpublished.

## Result

The phone page previously had hard-coded green action colors and purple badge/
focus colors. It now uses the Windows PC's current accent, read on demand through
`UISettings.GetColorValue(UIColorType.Accent)`. No Windows setting is changed.

- Initial load and the unpaired page obtain only a validated RGB accent alongside
  existing public installation/name metadata. No profile access is granted.
- The authenticated state response includes the current accent; the existing
  four-second state refresh updates it without restarting or re-pairing.
- The unpaired page polls public metadata on the same four-second cadence without
  repeatedly attempting authentication. Visible-page/resume updates are guarded
  against overlapping requests and do not erase pairing input or action feedback.
- Buttons, active borders/badges and keyboard focus follow the accent. Button
  text selects black or white using relative luminance for readable contrast.
  Phone light/dark mode still follows its own color-scheme preference.
- Server and browser accept only `#RRGGBB`, not arbitrary CSS. A Windows reader
  failure falls back safely without breaking pairing or authenticated reads.
- No new endpoint, remote preference editing, theme picker, pairing flow,
  permission, secret, Windows mutation or transport-security claim was added.
  The short rate-limit message and normal Pair button remain unchanged.

## Verification

- Focused Remote tests: **128 passed** in Debug and Release, no failures/skips.
- Full Debug and Release: **866 passed** each (65 Core + 801 Platform.Windows),
  no failures/skips.
- Browser assertions: **96 passed**, including live unpaired/authenticated color
  updates, contrast, badge/focus color, dark mode, visible-page refresh, retained
  input/feedback, invalid-color rejection and the prior minimal-error checks.
- Debug and Release app builds: **0 warnings / 0 errors**.
- `git diff --check`: passed; existing LF-to-CRLF advisories reviewed separately.
- The Windows test compares the provider with the actual current OS color without
  changing it. Browser color changes are synthetic; this is not a claim of a new
  physical iPhone/Safari test.

Physical follow-up: reopen the rebuilt Debug app and refresh Safari once to load
the new assets. Change the Windows accent manually; the visible page should
update within about four seconds. No code, cookie, QR or secret screenshot needed.

## Files

- `src/DisplayCore.App/App.xaml.cs`: inject the Windows reader.
- `src/DisplayCore.Platform.Windows/Remote/WindowsRemoteAppearance.cs`: on-demand OS read.
- `src/DisplayCore.Remote/RemoteAccentColor.cs`: strict RGB normalization/fallback.
- `src/DisplayCore.Remote/RemoteServer.cs`: read-only accent in public/state responses.
- `src/DisplayCore.Remote/RemoteProfileFacade.cs`: optional state accent field.
- `src/DisplayCore.Remote/Web/app.js` and `app.css`: polling and palette binding.
- `tests/DisplayCore.Platform.Windows.Tests/RemoteControlTests.cs` and
  `tools/Test-RemoteWeb.cjs`: Windows, contract, boundary and browser regressions.

Existing unrelated local changes are preserved. No commit, push, tag, package,
version, firewall, listener-address, network-category or mDNS change was made.
