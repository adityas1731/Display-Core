# Remote Control — physical acceptance and hardening

Acceptance run: 2026-10-10, local time UTC+05:30. Local, uncommitted, unreleased.

## Step 1 — pairing expiry/cancel and mobile acceptance

This follow-up is limited to existing pairing and physical mobile acceptance.
No mDNS, hostname/addressing/DHCP changes, capabilities, visual redesign, version,
packaging, or publication work is included. The user explicitly identifies the
physical device as **iPhone 13 / Safari / iOS 27.0** in the Step-1 request.

**Original Step-1 physical checklist: PASS**, with user-reported observations
distinguished from logs and automated tests below. The user explicitly confirmed
all four final checks (QR expiry/cancel, lockout/recovery, Safari Back isolation,
larger iOS text). Subsequently requested short rate-limit guidance is implemented
and automated verification is reported separately; its simplified presentation
has not yet been rechecked on the physical phone. No release/publication approval
is implied by acceptance, and Step 2 has not started.

Baseline at **21:04:00**: Windows Wi-Fi Private; exact listener
`192.168.1.153:48721`, PID **42252**; one non-revoked existing `iPhone` record.
At 21:04:59 the user created `Test for step 1` and subsequently revoked it.
That is separate from the expiry test, not evidence of an expiry bypass.

| Step-1 acceptance item | Current result / evidence |
| --- | --- |
| Pairing expiry | **PASS: user confirms QR and fallback-code denial.** Server pairing_started 21:05:28.060 → pairing_expired 21:06:28.676 (60.616 seconds), plus 21:07:06.812 → 21:08:07.311 (60.499 seconds). Device IDs unchanged across both expiries. User reports code stops working after countdown and Safari shows the clean generic denial below; final confirmation explicitly includes expired QR links. |
| Pairing cancel | **PASS: user confirms cancelled QR/code cannot pair.** Updated session 344de39d: pairing_started 21:17:03.725, pairing_cancelled 21:17:43.544, then pairing_rejected reason=no_active_session at 21:17:44.268 and 21:17:45.975. User confirms the phone shows the generic pairing-required denial after desktop Cancel. Device IDs/creation times unchanged at that check; no new paired identity from cancelled material. Subsequent fresh sessions succeed at 21:20:04.934 and 21:21:19.340, establishing server-side recovery. Tests independently cover immediate QR/code invalidation. |
| Single-use | **User-reported physical PASS.** In response to the specific fresh Private Safari pairing → same-code reuse in independent Chrome Incognito test, user confirms everything works as expected: replay denied and successful Safari session remains usable. Metadata subsequently shows exactly one new active identity created 21:31:17.188 alongside the pre-existing active identity; revoked records may be pruned by normal successful pairing. Do not infer credential contents from metadata. Concurrent and diagnostics tests independently confirm one credential only and replay rejection. |
| Pairing rate limiting | **PASS: user explicitly confirms five failures block that session and fresh pairing later works.** Real logs show exactly five pairing_failed requests at 21:10:48.995–21:10:51.872 after pairing_started 21:10:39.319. User observes the one-minute rate-limit message and successful recovery, but flags the conflict between that wait and the 60-second pairing lifetime; narrow guidance fix described below. Tests pass session destruction/global throttling without weakened limits. |
| iPhone portrait / keyboard | **User-reported physical PASS.** User confirms the requested portrait and keyboard open/dismiss checks all work, with no reported clipped controls or horizontal scrolling. Final confirmation includes larger iOS text keeping controls/content usable. Chromium checks remain separate evidence. |
| iPhone landscape / rotate back | **User-reported physical PASS.** User confirms landscape and rotation back to portrait work. No landscape redesign performed. |
| Safari reload / background / back | **User-reported physical PASS**, including phone restart. User confirms reload/background and retained pairing, and subsequently confirms Back cannot resurrect cancelled pairing or expose profiles to an unpaired browser. Single-use replay is separately confirmed above. |
| Desktop pairing UI functionality | **PASS for observed available-listener/pairing/revoke flow.** Accessibility inspection shows Running/private-LAN status, readable exact URL, Pair control, countdown (49 seconds observed), Cancel, paired/revoked labels and Revoke. User's physical tests exercise the visible QR/code/countdown and cancellation controls. Unavailable-listener error classifications remain backed by previous inspection and tests, not a newly induced network failure. No pairing secret was printed/captured. |
| Security regressions | **PASS: automated regressions plus the physical checks above.** Exact Private listener confirmed; focused auth/CSRF/Origin/CORS/Public-network/revocation tests pass. No trust-boundary weakening; active-LAN-MITM limitation remains explicit below. |

Cancellation clarification: the user reports "no it did not succeed, all working
as it should" after the cancelled attempts. This supports expected rejection,
not a claim that legitimate fresh pairing is broken. Which attempts used QR
versus fallback code were subsequently confirmed by the user's final "all passed"
response to the explicit remaining-check list. Later non-secret logs show
successful fresh pairing after cancellation; do not confuse these later legitimate
device additions with acceptance of the cancelled material.

On the user's instruction to proceed with remaining Step-1 checks, real-host
inspection confirms the current Debug app PID 52268 listens only on
192.168.1.153:48721 and Wi-Fi remains Private. A metadata-only baseline records
one active identity (created 21:21:19.331) and one revoked identity (created
21:28:11.751). No credential/code/bootstrap was read into tool output. The user
performed successful pairing followed by same-code replay from an independent
unpaired browser and reported the expected result. This is user-reported physical
evidence, separate from automated concurrent single-use tests.

### Step-1 defects and narrow fixes

Source inspection found missing non-secret diagnostics: `CancelPairingAsync()`
destroyed state silently, and requests against missing/unavailable pairing state
returned null without rejection events. This made cancelled/reused physical
attempts difficult to correlate. No token-validity bypass was observed.

`RemoteAuthority.cs` now logs `pairing_cancelled` only when pending material
actually exists; dialog cleanup after successful consumption is not mislabeled
as cancellation. Rejections log structured `expired`, `no_active_session`,
`unavailable`, or `attempt_limit` reasons. Failed attempts record only a safe reason
and ordinal count. No submitted code, token, cookie, CSRF or credential is logged
or retained to classify old attempts. Authentication responses, lifetime,
consumption, credential creation and all rate limits are unchanged.

Two new tests in `RemoteControlTests.cs` verify expiry/cancel/replay diagnostics,
no extra credential/device, preserved successful credential, five failures and
fresh recovery, with explicit secret-absence assertions.

Current Step-1 validation after these edits:

- Remote focused Debug and Release: **118 passed, 0 failed, 0 skipped** each.
- Full Debug: **856 passed, 0 failed, 0 skipped** (65 Core + 791 Platform.Windows).
- Full Release: **856 passed, 0 failed, 0 skipped**, same breakdown.
- Browser: **81 assertions passed**, Chromium emulation/loopback mocks only;
  includes placeholder absence and 13 minimal-feedback/fresh-material assertions.
- Release build: **0 warnings / 0 errors**.
- Updated Debug app build: **0 warnings / 0 errors**, completed after the user
  fully exited DisplayCore and a real-host check found no DisplayCore process.
  The Debug app output now contains the updated pairing diagnostics. Live replay
  confirms pairing_cancelled followed by two no_active_session rejections in the
  restarted app session 344de39d; no new device was persisted.
  An earlier attempted Debug build compiled successfully but failed its final copy because
  PID 42252 still locked DisplayCore.Remote.dll (10 MSB3026 copy-retry warnings,
  MSB3027/MSB3021 errors). A restricted process query had incorrectly suggested
  the app was closed; a real-host query confirmed the existing process. No process
  was killed. These copy-lock diagnostics are not compiler errors and are not
  represented as a successful build; the subsequent build above resolved the lock.
- Existing profile/display-settings Debug selection: **197 passed, 0 failed,
  0 skipped** after the change.
- `git diff --check`: exit 0; reviewed LF→CRLF advisories only. Explicit checks
  on untracked Step-1 files also found no trailing whitespace.

### Recorded UI observations for the later polish ticket

User confirms expired and desktop-cancelled attempts show:
"Pairing is required. This device may have been revoked or expired."
This is a safe, readable denial without technical details, but describes device
authentication rather than the failed bootstrap and does not clearly tell the
user to start a new desktop pairing session. User also reports that its visual
treatment does not stand out as an error. Record clearer bootstrap-specific copy
and restrained error prominence for Step 7. No aesthetic redesign or feedback
style change is made in Step 1; actual material invalidation remains correct.

Task-specific Step-1 edits so far: `src/DisplayCore.Remote/RemoteAuthority.cs`,
`tests/DisplayCore.Platform.Windows.Tests/RemoteControlTests.cs`, and this report.
UI polish observations will be recorded here for the later UI task, not acted on
unless a functional defect prevents acceptance. Step 2 is explicitly out of scope.

### User-requested placeholder cleanup

The user subsequently explicitly requested removing the phone one-time pairing
code placeholder. Removed only the sample digits from `Web/index.html`; retained
the visible label, numeric keyboard hint and one-time-code autocomplete. No
validation, authentication or error styling changed. A browser regression checks
that the code input has no placeholder at each of the four tested widths.
This explicit one-field request does not broaden the task into a UI redesign.
The additional task-specific files are `src/DisplayCore.Remote/Web/index.html`
and `tools/Test-RemoteWeb.cjs`.
After this cleanup, both Debug/Release app builds again passed with 0 warnings
and 0 errors; the full Debug and Release suites each passed 853 tests with no
failures/skips. The placeholder removal is in the rebuilt Debug app; reopen
DisplayCore and refresh Safari to load it. No publication/version changes made.

### User-requested pairing cooldown guidance fix

After confirming all final physical checks passed, the user reported that the
generic "Wait a minute, then try again" instruction conflicted with pairing's
60-second lifetime. Waiting does not renew or revive a pairing request. The
global fixed-window limit and desktop pairing lifetime have different starting
points, so the actual remaining cooldown may be less than 60 seconds.

Narrow fix, with no security-limit changes:

- `RemoteRateLimits.cs` exposes the existing window's remaining duration through
  an overload. Counts, five-request global pairing budget, fixed reset boundary,
  bounded table behavior and existing callers' admission results are unchanged.
- `RemoteServer.cs` supplies integer-ceiling `Retry-After` seconds on global
  pairing and general-request throttling. It does not extend pairing, reset the
  global budget on a new desktop request, or issue credentials during cooldown.
- `Web/app.js` now presents just: "Too many attempts. Wait a minute, then get a
  new code on your PC." The initially implemented countdown/button-label changes
  and automatic field/QR resets were removed at the user's explicit request for
  minimal UI. Pair remains its normal label and is disabled only while a request
  is in flight, with a submission guard against concurrent requests. Code input
  and the QR form remain untouched on rate-limit errors. There is no countdown,
  automatic retry, replacement message or remote desktop-session creation.
  Retry-After metadata remains available, but this UI does not consume it;
  actual cooldown admission and pairing expiry are still enforced by the server.
- Three new `RemoteControlTests.cs` tests cover remaining delay/rounding, denied
  attempts not extending the rate window, fresh desktop sessions not bypassing
  global cooldown, old-material denial after waiting, unchanged 60-second expiry,
  fresh-material recovery, and the general-request budget's header.
- `Test-RemoteWeb.cjs` tests exact short copy, normal enabled Pair button after
  rejection, retained entered code, QR flow not unexpectedly becoming a code
  form, no automatic retry/message replacement after 65 seconds of browser-clock
  advancement, layout, and successful fresh-code recovery. Synthetic Retry-After
  does not shorten the production server's window.

Final automated counts/builds are listed above and include this fix. The original
physical checklist was accepted before this requested follow-up; the new
short message needs a quick physical Safari recheck after reopening the
rebuilt Debug app and refreshing the phone. This is not claimed as already done.
Broader error styling/expired-or-cancelled-specific copy remains a later polish
item. No mDNS/addressing/DHCP redesign, commit, push, tag, packaging, version,
installer, firewall or Windows network-category changes were performed.

## Status

This and the later baseline sections preserve the earlier acceptance run.
Their then-pending observations are superseded by the Step-1 matrix above where
explicitly confirmed; DHCP/addressing and other future work are not part of Step 1.

**Earlier baseline: partial physical acceptance; not yet release-ready.** Real iPhone pairing,
two physical profile changes, revocation, and listener shutdown on Off are now
established, including reconnect after On without re-pairing. Close-to-tray and
full-exit/restart behavior also pass. Physical Wi-Fi disconnect/reconnect
stopped and restored the exact listener. Remaining mobile/pairing checks are
listed below. One small shutdown-admission hardening change was implemented.
No stop-condition defect has been observed in the checks completed so far.

Evidence labels distinguish Windows inspection / real server logs, user-reported
physical observations, source inspection, and isolated automated regression tests.
Automated simulations are not represented as physical device testing.

## Real machine and phone

| Item | Evidence / result |
| --- | --- |
| Windows network | Windows inspection: Wi-Fi, interface index 5, **Private**. It was Public during the earlier startup-fix run; this acceptance run observes the user's changed category. |
| Selected interface | Physical RZ616 Wi-Fi 6E 160MHz, adapter `{18E84213-0AAE-4DCC-A347-4EF886AAEB82}`, `192.168.1.153/24`. |
| Listener | Windows inspection: exactly `192.168.1.153:48721`, Listen, owning PID **23904**. No wildcard listener on this port. |
| Owner | `C:\Project\Monitor\src\DisplayCore.App\bin\Debug\net8.0-windows10.0.19041.0\win-x64\DisplayCore.exe`; process started 20:33:27. Only one DisplayCore process was present in the initial inspection. |
| Startup | Session `55899e15`: network_selected, bind_starting, server_started, bind_succeeded at 20:33:29. |
| Phone | User confirms physical iPhone, Safari, **iOS 27.0**. Original friendly name `Iphone 13`; this name is not independent proof of hardware model. Safari version not supplied. |
| Address | Real authenticated requests served by `http://192.168.1.153:48721`; no credential or bootstrap URL is retained in this report. |
| Pairing | Initial server pairing_succeeded 19:35:34; same device authenticated after process restart at 20:33:48. User confirmed the subsequent Applies came from physical Safari. Exact QR-versus-code method remains to be confirmed. |
| Saved profiles / Current | User confirms phone Current profile updated after real Applies; saved-profile availability is demonstrated by those requests. Desktop visual Current badge verification remains separate. |
| Last seen | Persisted last-seen advanced from initial pairing to 20:33:48; normal device_authenticated event confirms successful authenticated traffic. |

### Two real Applies in one session

| Action | Logged execution | Physical result |
| --- | --- | --- |
| Laptop | 20:33:53.094–20:33:53.458; transaction `11fa2ac3`, requested 1 enabled display from a 3-active-display rollback baseline. | User confirms monitors changed correctly and Safari Current updated. |
| All 3 | 20:34:00.640–20:34:00.868; transaction `bd5378ac`, requested 3 enabled displays from a 1-active-display rollback baseline. | User confirms monitors changed correctly and Safari Current updated, with both Applies from the physical iPhone. |

Both transaction logs show `ProfileCommandService` source Remote →
`DisplayProfileService` → `WindowsDisplayProfileApplier`, rollback-baseline
capture, successful `SDC_VALIDATE`, successful `SDC_APPLY` (return code 0),
verification attempt 1 success, and `finalTopologyVerified=true`.
No restart or pairing intervened between these two transactions.

The `tv` profile was also rejected at preflight because its required display was
unavailable. Logs show `nativeMutationAttempted=false` and the safe remote status
`validation_rejected`. User confirms Safari displays the safe message:
"Windows rejected this profile before applying it."
Transient display-discovery warnings occurred after the Laptop topology change:
zero attached wallpaper monitors matched device evidence. These are runtime
diagnostic warnings, not build/test warnings or a failed topology verification.

## Real denial, revocation, and Off checks

- A separate, unpaired in-app browser loaded the real LAN page. It showed Not
  paired, device-name/code fields, and the trusted-LAN HTTP warning. No saved
  profile names or Current profile appeared. Captured warning/error console
  entries were empty at initial inspection. The URL contained no bootstrap secret;
  physical Safari post-pairing URL cleanup is not yet confirmed by the user.
- A cookie-free HTTP client made GET requests to `me`, `state`, and `profiles`,
  then three POST attempts to Apply the existing All 3 profile with the exact
  same-origin header. All six returned **401** and only
  `{"error":"authentication_required"}`. Source and tests confirm these denials
  occur before profile service dispatch. This is a separate local browser/client,
  not a second physical LAN device.
- Desktop revoke event at **20:45:18.362** was followed by authentication_failed
  events. User reports Safari was revoked too and asked to pair again. A direct
  replay of the old credential was deliberately not collected from the phone;
  credential invalidation/replay is additionally covered by isolated tests.
- Re-pairing succeeded at **20:46:36.890**, with a new device ID and creation time,
  friendly name `iPhone`, browser summary iPhone · Safari. Production source
  creates a fresh random credential for every successful pairing. Old revoked
  identity is not reused; old-credential denial is regression-tested.
- Off: `server_stopped` at **20:46:55.788**. Windows inspection found no listener
  on port 48721; persisted Enabled=false and the new non-revoked device record
  remained. Desktop UI showed Off / No listener is running. The unpaired browser's
  Refresh connection changed to Server unavailable / Cannot reach DisplayCore.
- On: selected the same Wi-Fi address, bind/server success at **20:49:26.813**,
  still PID 23904. The new device authenticated at **20:49:28.902**. User confirms
  Safari lost connection while Off and recovered profiles after On without
  re-pairing. This physically validates credential retention through Off/On.
- Close to tray: native window inventory no longer contained DisplayCore, while
  Windows inspection still found PID **23904** and its exact-address listener.
  User confirms Safari profiles/refresh remained usable after normal window X.
- Full exit: shutdown began **20:51:38.429**, server_stopped at **20:52:03.810**.
  Windows inspection at 20:52:09 found **no listener and no DisplayCore process**.
  User confirms Safari lost connection. This was a ~25-second shutdown drain,
  not an immediate socket closure. No orphan process or listener remained.
- Restart after hardening: new session `398b3ace`, exact same Private Wi-Fi
  endpoint bound at **20:54:35.779**, PID **42252**, same workspace Debug path.
  Existing new iPhone identity authenticated at **20:54:47.373**. User confirms
  Safari recovered profiles without pairing again; saved On state was honored.
- Wi-Fi disconnect/reconnect: session `398b3ace` rejected Wi-Fi as Down at
  **20:56:25.972**, then server_stopped at **20:56:25.978**. It discovered the same
  adapter Up / Private at **20:56:46.158**, selected `192.168.1.153`, and rebound
  successfully at **20:56:46.176**, still PID 42252. No different-interface
  fallback occurred. Address did not change, so actual DHCP address-change
  handling remains untested physically. The same device's last-seen advanced to
  **20:57:25.248**, with successful authenticated requests after recovery.
- Post-hardening live requests also applied Vertical at **20:58:05.122–.784**
  and All 3 at **20:58:15.710–20:58:16.047**, with an unavailable-tv rejection
  between them. These are real server results; their physical visual observations
  are not inferred from logs alone.

### Shutdown-admission hardening

During the pre-fix exit, a device_authenticated event at 20:51:44 occurred after
shutdown began. Source showed controller disposal waited for watcher cleanup
before calling the server stop/admission guard. No post-exit orphan or raced
profile Apply was observed, but waiting to close admission was unnecessary.

`RemoteControlController.DisposeAsync()` now calls `DenyNewRequests()` before
lifetime cancellation and watcher cleanup. Existing server generation checks
deny new requests immediately; already-owned transaction cancellation/rollback
and orderly listener disposal remain unchanged. This does not promise immediate
socket closure or eliminate all graceful-shutdown delay. The regression observes
admission from a lifetime-cancellation callback and asserts it is already closed,
with persisted Enabled intent unchanged. Focused and full suites pass after it.
Physical immediate-denial timing on a second exit is still unmeasured.

## Automated and source-backed security evidence

Final reruns after the shutdown guard, using freshly rebuilt binaries:

- Full Debug: **851 passed, 0 failed, 0 skipped** (65 Core + 786 Platform.Windows).
- Full Release: **851 passed, 0 failed, 0 skipped**, same breakdown.
- Focused Remote Control Debug and Release: **113 passed, 0 failed, 0 skipped** each.
- Existing profile/display-settings focused Debug selection: **197 passed,
  0 failed, 0 skipped**; full suites also cover the Core profile tests.
- Browser regression: **64 assertions passed** across 320×568, 375×667,
  390×844, 430×932. Chromium emulation / loopback mocks, not Safari hardware.
- Actual Kestrel regression now passed on a Windows-qualified Private adapter
  using an ephemeral port, then disposed its listener. It did not modify live
  Remote Control preferences or apply hardware profiles.
- `git diff --check`: exit 0. Git emitted normal LF→CRLF conversion advisories;
  no whitespace errors. New report also requires a separate whitespace check
  because untracked files are not included by git diff.
- Fresh Debug and Release builds after hardening: **0 warnings / 0 errors** each.

Passing focused regressions cover default Off, Private physical IPv4-only
selection, Public/virtual/tunnel rejection, exact subnet/Host/Origin checks,
unpaired read/Apply denial, minimal public data, strict bounded payloads,
desktop-initiated single-use pairing, expiry/cancel/replacement, five-failure
pairing lockout and global throttling, credential persistence/revocation/expiry,
CSRF, allowlisted operations, safe failures, token-free logs, serialized/busy
profile transactions, rollback/result mapping, DHCP/disconnect/reconnect and
full listener disposal. Full suites include existing profile and display
transaction safeguards.

Source inspection confirms no generic command, PowerShell, filesystem/settings
dispatch, CORS middleware, wildcard/environment URL binding, UPnP or forwarding
configuration. The real engine logs demonstrate that remote Apply uses the
existing Windows profile transaction path. No protections were weakened for
acceptance testing. Normal REMOTE lifecycle logs inspected here contain
non-secret event metadata only; secret-absence assertions additionally compare
generated pairing codes/tokens/cookies/CSRF values against captured test logs.
No production credential was extracted or printed to perform these checks.

## Earlier physical-check / release-gate record (superseded where confirmed above)

1. Confirm physical Safari recovery after the recorded network reconnection.
   Actual DHCP address-change acceptance is not yet performed; do not force a
   router change or bind another interface. Same-address listener recovery passed.
2. Confirm desktop QR and fallback code visible, expiry/cancel behavior and
   single-use rejection with physical Safari; do not send secrets in chat.
3. Confirm phone portrait/landscape, no horizontal overflow, readable names,
   comfortable targets, loading/duplicate-tap suppression, visible success,
   safe failure text, disconnected and revoked states; confirm post-pair URL
   contains no token. Destructive native apply/rollback failures must not be
   induced on the real machine merely for coverage.
4. Explicit desktop Current-profile visual confirmation; optional separate
   physical unpaired LAN device and controlled invalid-code sanity. Existing
   automated coverage is not a substitute for these physical checks.

Windows computer-use skill prohibits automating authentication dialogs or
in-app security settings. The user performs pair/revoke/Off/On; the agent uses
read-only OS/server evidence. Phone physical observations come from the user.

## Known limitations and changes

**HTTP on a trusted LAN does not protect pairing or credentials against an active
LAN MITM attacker. No end-to-end transport-security claim is made.** No TLS
redesign is included. IP-scoped browser cookies can require re-pairing if the
DHCP host address changes, even though installation/device identity persists.

Task-specific changed files: `src/DisplayCore.Remote/RemoteControlController.cs`
(early shutdown admission denial),
`tests/DisplayCore.Platform.Windows.Tests/RemoteControlTests.cs` (one regression),
and this acceptance report. Existing local Phase 1/startup changes,
unrelated diagnostic ZIP and performance material remain untouched.
No commit, push, tag, package, version, installer, firewall, Windows category,
UPnP, or forwarding change was made by this acceptance task.
