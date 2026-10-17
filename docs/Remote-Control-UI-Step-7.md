# Step 7 — Remote Control UI overhaul

Implemented 11 October 2026 from the user's desktop/mobile reference. This changes presentation, not pairing authority or transport.

## Desktop

- Dedicated Remote Control sidebar page with the existing page title, transitions and navigation shell. Settings retains an Open Remote Control shortcut.
- Separate connection/network and paired-device cards using the app's existing themed surfaces.
- Running/off/unavailable state, selected Private LAN network, port, primary server address and diagnostic LAN fallback remain real controller values.
- Inline primary/fallback copy controls, Rediscover/Retry and Open locally retain the existing selected-network policy.
- Network/address fields stack below 680px of actual section width. Action groups stack below 520px, on opening and resizing.
- Paired-device icons, browser metadata, paired/last-seen dates and Revoke actions. Revoked records remain hidden, not removed from authentication storage.
- Windows accent resources, native theme-aware text/buttons/surfaces and live themed dividers. Light, dark and high-contrast resources reuse the existing app design system.
- Pairing modal, expiry, mobile consent, accent confirmation and red rejection retain their existing behavior.

## Phone/browser

- Compact DisplayCore header, accent-derived connection card, current configuration summary and compact profile rows.
- Profiles use actual saved names and display counts, not invented descriptions or name-based gaming/work categories. All untrusted text still uses textContent.
- Address/copy uses the current browser origin. Production .local addressing and numeric fallback policy are unchanged; screenshot localhost addresses belong only to synthetic fixtures.
- Refresh and connection-loss states remain live. The existing logout action explicitly says Disconnect & unpair, because it revokes this browser's pairing.
- Name and code remain required; Slide to connect still needs desktop confirmation.
- Automatic phone/browser light/dark theme, optional local theme toggle, stored browser-only preference and reduced-motion/forced-color support. Windows accent polling and contrast selection are retained.
- HTTP clipboard APIs may be unavailable. Copy falls back to selecting the displayed address, with a short instruction; no deprecated hidden clipboard command.
- No saved profiles has an explicit PC-creation empty state.
- No dummy settings, overflow menu or multi-server discovery controls were added just to imitate the illustration.

## Scope and preserved boundary

The server authority, dispatcher, consent WebSocket implementation, browser consent gesture implementation, controller/discovery, Windows mDNS and remote persistence store match their Step 6 SHA-256 hashes. Existing security/consent regression source files also match. Ten selected boundary/persistence files were checked.

No new API route, authentication change, credential migration, package/dependency, listener binding change, certificate setup or server identity change. No real pairing, revocation, profile application, DHCP or firewall test was performed. Existing unrelated working-tree changes remain preserved.

## Validation

| Check | Result |
|---|---|
| Debug build | PASS — 0 warnings/errors |
| Release build | PASS — 0 warnings/errors |
| Full Debug suite | 963 passed: Core 65 + Windows/Application 898; 0 failed/skipped |
| Full Release suite | 963 passed: Core 65 + Windows/Application 898; 0 failed/skipped |
| New native markup/navigation/theme/reflow regressions | 4 passed in both suites |
| Browser contracts, consent, layout, theme and clipboard | 275 assertions passed |
| Multi-client browser regressions | 38 assertions passed |
| Combined browser assertions | 313 passed |
| Browser screenshots | Light/dark, 320/375/390/430px; synthetic profiles only |
| JavaScript syntax and XML parsing | PASS |
| Changed/untracked whitespace and conflict scan | PASS |
| git diff --check | PASS |

Browser checks include mandatory code, denied/expired/rejected pairing, deliberate slide/keyboard consent, duplicate apply prevention, safe long names, revocation, connection loss/recovery, multi-client convergence, accent polling/contrast and system/explicit theme persistence. They use Chromium emulation, not physical Safari acceptance.

Native builds/markup regressions pass. Windows visual runtime inspection remains pending: launching the rebuilt Debug executable redirected to the already running installed instance at C:/Program Files/DisplayCore/DisplayCore.exe. The user was asked to exit that instance through the tray; it was not terminated or replaced by this task.

## Evidence and handoff

- TRX: artifacts/step7/tests/step7-verified-debug_*.trx and step7-verified-release_*.trx.
- Browser screenshots: artifacts/step7/screenshots/client-light-*.png and client-dark-*.png.
- Updated Debug executable: C:/Project/Monitor/src/DisplayCore.App/bin/Debug/net8.0-windows10.0.19041.0/win-x64/DisplayCore.exe.
- Exit the older tray instance before opening this build, then open Remote Control in the sidebar and refresh the existing phone page.
- No commit, push, package, tag or version change.
