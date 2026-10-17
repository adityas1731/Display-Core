# Remote Control — Slide-to-Approve redesign

Implementation and automated validation: 11 October 2026.

Latest copy/style follow-up: [Touch Echo polish and pending roadmap](Remote-Control-Touch-Echo-Polish-Roadmap.md). It changes the slider label to Slide to connect and reuses the actual Settings pairing action style; the earlier presentation descriptions below are historical.

## Result

The old free-drawing canvas is removed from both devices. The phone now has a compact, handle-only Slide to approve control. Windows has a normal confirmation prompt, not a slider or mirrored-motion surface.

Name + PIN bootstrap, HTTP transport, listener restrictions, authentication, saved credentials, mDNS/discovery, profile APIs and revocation remain unchanged. The existing RemoteAuthority remains the owner of consent; only its Touch Echo interaction state and approval prerequisites changed. No new authority, capability, dependencies, certificates, version change, commit, push, tag or package was introduced.

## Interaction and consent

| Item | Implemented behavior |
|---|---|
| Completion threshold | 93% of horizontal handle travel |
| Initial state | Neutral track, arrow handle, Slide to approve |
| During drag | Handle follows input directly; progressive green fill; label fades to avoid overlap |
| Partial release | 180 ms return to start; no mobile approval |
| Rapid re-grab | Returning handle must settle at the start before another pointer drag can begin |
| Completion | One mobile approval message; snaps to end; green ✓ Request sent after server acknowledgement; waits for PC confirmation |
| Mobile action | The slide itself is approval; no second Approve button |
| Windows before slide | Connection request from the named phone; waiting for the slide; Confirm disabled |
| Windows after slide | Confirm this connection?; equal-width Confirm (Windows accent) and Reject (red) buttons |
| Trust issuance | Requires mobile and desktop approval for the same live, connected, unexpired pending admission |
| Desktop-first click | Rejected by authority, not merely disabled in presentation |
| Cancel/reject | Clears the pending admission, connection lease and partial consent |
| Expiry | Original 60-second deadline retained; dragging and approving do not extend it |

The slider starts only on its handle. Track taps, clicks, tiny drags and 50%/90% drags cannot approve. Pointer Events unify touch and mouse; pointer capture handles release, cancellation and loss of capture. Only the handle blocks touch scrolling, leaving ordinary scrolling outside it available.

The existing green default used by DisplayCore Remote (#007a55) provides success feedback independent of a changed Windows accent. The entire page does not turn green. Settling uses 180 ms transitions, disabled by reduced-motion preference.

## Session and security preservation

The pending WebSocket still receives its random receipt in the first bounded frame, never in the URL. Existing exact-Origin/Host/subnet gates, connection/frame/rate bounds, exclusive lease and original expiry remain intact. Its input now carries a scalar slider progress and increasing sequence number, rather than freehand x/y coordinates.

The authority requires an active attempt from zero, a progress update reaching at least 0.93, and the explicit completion event. A release/cancel resets progress without approving. Mobile approval alone cannot claim credentials. Desktop approval requires mobile approval, and the final claim still requires both flags, the correct receipt and live lease. Issuance remains single-use; persistence failure cannot resurrect admission.

Duplicates at or below the last accepted sequence are harmless and cannot advance state. Repeated completion of an already-approved live admission is idempotent; it does not create another device. Events/approvals from expired, cancelled, disconnected or replaced sessions cannot approve a new session. An old lease cannot cancel a replacement.

Slide-to-Approve expresses deliberate consent, not cryptographic identity, encryption or MITM resistance. The existing trusted-LAN HTTP interception limitation remains. No transport security claim was added.

## Accessibility

The handle exposes an accessible slider label, percentage, Pending/Request sent value text and disabled state. Feedback remains a live status region; expired/rejected sessions remove the stale approval view and show the failure status.

An evaluated keyboard alternative requires ten separate Right Arrow presses to traverse the same threshold. Auto-repeat is ignored. Enter, Space, End and simple clicks do not approve; Home/Escape reset. This is documented in assistive text, rather than silently providing a one-key approval shortcut. Tests check nine presses are insufficient and the tenth completes once. Actual VoiceOver/physical Safari accessibility behavior is still pending.

## Files changed

- src/DisplayCore.Remote/RemoteTouchEcho.cs — progress/consent contract and 0.93 threshold; obsolete drawing/readiness fields removed.
- src/DisplayCore.Remote/RemoteAuthority.cs — replace arbitrary motion threshold with slider validation; mobile-first desktop gate; idempotent completion.
- src/DisplayCore.Remote/RemoteServer.TouchEcho.cs — adapt bounded existing input DTO to progress; networking/lifecycle unchanged.
- src/DisplayCore.Remote/Web/touch-echo.js — replace canvas rendering with guided pointer/keyboard slider, one completion, safe reset and existing cleanup.
- src/DisplayCore.Remote/Web/index.html and app.css — slider markup, compact theme-aware track, green success, responsive text and reduced motion.
- src/DisplayCore.App/MainWindow.RemoteControl.cs — compact confirmation, immediate mobile status and desktop approval gating.
- tests/DisplayCore.Platform.Windows.Tests/RemoteTouchEchoTests.cs — 24 focused authority/real-socket cases.
- tests/DisplayCore.Platform.Windows.Tests/RemoteTlsTests.cs and RemoteControlTests.cs — update isolated pairing helpers and dual-consent assertions.
- tests/DisplayCore.Platform.Windows.Tests/RemoteDiscoveryTests.cs — wait for mobile consent in the existing isolated live smoke.
- tools/Test-RemoteWeb.cjs and Test-RemotePairingLive.cjs — slider browser regressions and real-server pairing.
- docs/Remote-Control-Slide-To-Approve.md — this report.

Removed: src/DisplayCore.App/RemoteTouchEchoSurface.cs. It was used only by the discarded native mirrored surface. The session/transport/authority files remain. There is no remaining canvas, arbitrary movement distance, freehand coordinate state or continuous drawing animation in the pairing flow.

Existing unrelated dirty-tree work was preserved.

## Automated validation

| Check | Result |
|---|---|
| Touch Echo focused tests | 24 passed; 0 failures/skips |
| Remote Control focused tests | 194 passed; 0 failures/skips |
| Debug Windows suite | 867 passed; 0 failures/skips |
| Debug Core suite | 65 passed; 0 failures/skips |
| **Debug total** | **932 passed** |
| Release Windows suite | 867 passed; 0 failures/skips |
| Release Core suite | 65 passed; 0 failures/skips |
| **Release total** | **932 passed** |
| Browser suite | 209 assertions passed |
| Isolated real-server browser pairing + mDNS smoke | Passed; synthetic credentials/profile facade |
| Debug app build | Passed; 0 warnings/errors |
| Release app build | Passed; 0 warnings/errors |
| git diff --check | Passed; no whitespace errors |

Focused cases are subsets of the Windows total, not additional cases. The opt-in live smoke reruns one existing suite case with its network opt-in enabled.

Both complete .NET suites were run after the consent changes. Final browser checks and builds include the subsequent CSS text-scaling and safe reset refinements. Browser checks cover 320/375/390/430 px portrait, 568/844 px landscape, enlarged text, light/dark state, tap/click/tiny/50%/90% rejection, near-complete success, single completion, green acknowledgement, waiting-for-desktop, rejection, expiry, backgrounding, disconnection, delayed delivery, keyboard and reduced motion. The real-server smoke completed the new slide, desktop approval, cookie issuance, profiles and reload.

Protocol cases cover threshold boundaries, malformed/non-finite/out-of-range progress, invalid order, stale sequences, replacement sessions, duplicate completion/claim, partial resets, mobile-only consent, desktop-first denial, rejection after mobile consent, original expiry, disconnect, stop/restart, invalid receipts, wrong Origin, concurrent sockets, oversized frames and rate limits.

Builds reported no warnings. Git printed pre-existing LF-to-CRLF conversion notices for dirty tracked files; these are not build warnings or whitespace failures. No changes to Windows Firewall, DHCP, router configuration, real paired devices or physical monitor layout were made by validation.

The initial browser screenshot assertion sampled an in-progress color transition; it now waits for settling. Further browser tests exposed rapid re-grabs during reset, addressed by requiring the handle to settle before another pointer drag. Final runs have no failures.

## Physical acceptance — still pending

Chromium emulation and a browser against a real isolated Windows LAN server are not physical iPhone acceptance. The native confirmation dialog's visual appearance and physical touch feel were not inspected on the user's Windows/iPhone pair.

1. Open the rebuilt Debug DisplayCore app with its neighboring output files.
2. In Settings → Remote Control, start Pair a new device. Use a separate unpaired Safari context on the iPhone, preserving existing paired devices.
3. Scan the QR and submit the existing name/PIN within the countdown.
4. Confirm Slide to approve shows the slider, without the duplicated hint below it. Try a partial slide; it must return without approval.
5. Slide fully; the phone must turn green ✓ Request sent and wait for the computer, not claim the device is already approved.
6. Windows must show Connection request, From the named device, and Confirm this connection?, but the phone must not have profile access yet.
7. Click Confirm on Windows; pairing should complete and profiles become available. Confirm uses the Windows accent; Reject is red and matches its size.
8. In separate fresh sessions test Windows Reject after mobile approval, expiry, phone disconnection, repeated rapid input and landscape.
9. Verify an already paired browser still reconnects without re-pairing.

Do not claim physical acceptance until those results are observed. Existing HTTP/trusted-LAN risk is unchanged.

## Confirmation presentation polish — 11 October 2026

The phone heading is now Slide to approve. After its gesture, the control says Request sent, including accessible value text, while the existing computer-confirmation wait remains. The redundant initial caption under the slider is removed. Windows groups the two equal-width, 44px-high actions inside the request card instead of separating a neutral Approve button from an accent-colored Reject footer. Confirm uses the same system AccentButton resources as the app's other Windows-accent actions; Reject uses the theme's danger color. Hover/pressed states retain those meanings. There is no default auto-confirm action, and Confirm remains disabled until mobile consent arrives.

This follow-up changes presentation only. Approval prerequisites, session expiry, claim, credentials and networking are unchanged. Follow-up validation: 211 browser assertions and 24 focused consent tests passed; Debug build passed with zero warnings/errors. The initial test command filtered on the file name rather than the partial class and matched no tests; the corrected Echo_ filter ran all 24. Native Windows visual and physical Safari acceptance are not claimed.
