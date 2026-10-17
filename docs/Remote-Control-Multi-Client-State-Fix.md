# Remote Control: multi-client state and false reconnect fix

Date: 2026-10-11. Implementation and automated validation complete; physical two-client acceptance passed by user report.

## Root cause and reproduction

The old browser `refresh()` catch treated **every** read error as connection loss whenever a CSRF token existed. Thus HTTP 409 Busy, HTTP 429, an HTTP 500 state-read failure, or an unreadable response could produce `Connection lost · Reconnecting…` despite a reachable listener and valid device credential.

An isolated two-Chromium-client reproduction against a synthetic HTTP server returned 409 on Client B's state read. Before the fix, B displayed exactly `Connection lost · Reconnecting…`; the connected-state assertion failed. This is a reproduced classification bug, not an assertion that the physical iPhone failure's precise HTTP response was captured. No physical Safari request trace was available.

There was also a real contention path: RemoteProfileFacade called profile ListAsync and the shared WallpaperReconciliationService display provider. Profile preflight holds the profile-store session while discovering displays; identity/wallpaper discovery serialize through their own gates. Consequently a remote state query could wait, fail reading the locked store, or exceed the browser's five-second read deadline. The store session is held during preflight, **not the entire native Apply transaction**. `/me` never traverses these profile/display paths. The mutation coordinator itself is non-waiting; it was not a global HTTP-server lock.

There is no existing profile-state event channel. Touch Echo's channel is for pairing and is deliberately not repurposed.

## Implementation

- `/state` and `/profiles` return authenticated HTTP 409 `{ "error": "busy" }` immediately during a display mutation. No intermediate topology is advertised as authoritative.
- Outside mutation, one shared discovery task serves concurrent readers. A request waits at most one second before receiving Busy; slow unfinished discovery is reused, not multiplied by every browser. The discovery cancellation budget is ten seconds. Each caller's cancellation affects only its wait, not another caller's discovery.
- A completed, previously unconsumed discovery is handed to the retrying caller; then the next read discovers afresh. There is no permanent current-profile cache and no optimistic "last applied" substitution.
- Mutation revision counters invalidate reads spanning a profile or desktop display change, including changes that start and finish during the read. Mutation serialization and native transaction logic are unchanged.
- Busy supplies Retry-After 1. Browser Busy/rate-limit/transient HTTP errors retain connection and authentication. 401/403 return to pairing; server identity mismatch also requires explicit pairing. Network/abort failures and HTTP 503 genuinely reconnect, with retry backoff capped at fifteen seconds.
- Apply immediately labels its button `Applying…`; the final POST result clears that label and pending state before the state fetch. A normal poll cannot swallow the Apply click, clear its loading early, or overwrite the final transaction with a stale response. Obsolete browser reads can be cancelled without cancelling Windows Apply.
- A state fetch starts immediately after the POST result. Passive visible-page polling is 1.5 seconds. Hidden pages stop polling; foreground return refreshes immediately. Reads are serialized and queued refresh requests coalesce.
- `/me` initializes the session; subsequent `/state` responses include the persistent server ID so identity is checked on every state read without a redundant `/me` request on every poll. Every state read still independently authenticates the device on the server.
- Cancelled obsolete HTTP reads no longer log a listener failure. Apply continues to use server lifetime cancellation, not the browser request cancellation token.

## Lifecycle and security review

Kestrel restart during normal Apply: **No**, supported by source tracing and the new two-client actual-Kestrel test. That test keeps two authenticated HTTP clients connected on a temporary selected Private LAN listener, holds an in-memory transaction open, verifies `/me` 200 and `/state` 409, completes Apply, and verifies identical final state plus one server-start log and no server-stop log.

Unnecessary mDNS restart: **No**, supported by source tracing and a lifecycle regression with listener start/stop and discovery-announcement counts. A profile change followed by the network watcher reconciliation leaves all counts and hostname unchanged when the selected LAN address is unchanged. This is not a physical DHCP acceptance result.

App.xaml.cs wires profile completion to desktop display refresh, not Remote Control reconfiguration. Display refresh notifications do not enter the selected-network watcher. RemoteControlController rebinds for actual selected-network/listener lifecycle changes, not current-profile changes.

No changes to Private-LAN-only binding, mDNS identity, Host/Origin validation, device cookies, CSRF, pairing authority, Touch Echo, dual consent, expiry, replay prevention, revocation, rate-limit values, or profile-only permissions. Device credentials and records are neither replaced nor revoked by Apply. State reads do not issue new cookies. Client A logout/revocation leaves B authenticated; B revocation leaves A authenticated.

## Measured timings

Latest Chromium run against a **synthetic** backend (900 ms requested transaction delay and 200 ms requested state delay):

| Measurement | Actual elapsed |
|---|---:|
| Button click to HTTP request received | 1 ms |
| Apply request duration, request received to response sent | 902 ms |
| Synthetic backend transaction duration | 902 ms |
| Response sent to loading cleared in browser | 2 ms |
| Response sent to initiating Current profile rendered | 217 ms |
| Backend completion to second client's Current profile rendered | 870 ms |

Response measurements start at the synthetic server's response-send timestamp, so they include local delivery/processing. The browser observer checks the actual loading label and Current text. Separate assertions check immediate post-response state-request dispatch and loading completion before a delayed state response.

Before: passive polls were four seconds apart; initiating refresh fetched `/me` then `/state`. The old code already released its pending flag after the POST, but had no per-button Applying label; there is no measured physical before/after Windows transaction comparison. After: one immediate state read, 1.5-second passive cadence, explicit button loading ending at POST completion, and no false reconnect on ordinary read conditions.

These are measured browser/backend-fixture timings, **not** real Windows Apply duration or physical Safari measurements. Windows transaction/verification duration is intentionally unchanged.

## Validation

| Check | Result |
|---|---:|
| Focused Remote Control tests | 208 passed |
| New multi-client .NET tests, included above | 11 passed |
| Focused profile filter run | 164 passed |
| Existing browser assertions (pairing, Touch Echo, accent, stable-origin recovery, layout) | 211 passed |
| New two-client browser assertions | 38 passed |
| Combined browser assertions | 249 passed |
| Full Debug suite | 946 passed: Core 65 + Windows/Application 881 |
| Full Release suite | 946 passed: Core 65 + Windows/Application 881 |
| Final Debug app build | 0 warnings, 0 errors |
| Final Release app build | 0 warnings, 0 errors |
| git diff --check | PASS; existing LF-to-CRLF notices only |

Final results have zero failures. During development, test compilation caught an incorrect test-only device property and a missing network-catalog logger argument; both were corrected before these final runs. A browser test observer was also restored after navigation. The deliberately failing pre-fix reproduction is retained behind `DISPLAYCORE_REPRO_BASELINE=1`.

False reconnect fix: **PASS (automated)**. Genuine network/503 reconnect and recovery: **PASS (automated)**. Multi-client auth isolation: **PASS (API and browser tests)**. Success, validation rejection, verification failure, rollback success/failure, slow discovery, cancelled callers, completed slow-read retry, foreground refresh, and Apply during an in-flight poll are covered.

Final Debug output uses an isolated build directory because the user reopened the usual Debug app during acceptance preparation; the running process was left untouched:

`C:\Project\Monitor\artifacts\RemoteMultiClient-Debug\DisplayCore.exe`

Release output:

`C:\Project\Monitor\src\DisplayCore.App\bin\Release\net8.0-windows10.0.19041.0\win-x64\DisplayCore.exe`

## Files changed in this ticket

- src/DisplayCore.Application/Displays/DisplayMutationCoordinator.cs
- src/DisplayCore.Application/Profiles/ProfileCommandService.cs
- src/DisplayCore.Remote/RemoteProfileFacade.cs
- src/DisplayCore.Remote/RemoteServer.cs
- src/DisplayCore.Remote/Web/app.js
- tests/DisplayCore.Platform.Windows.Tests/RemoteControlTests.cs (listener-count fixture only)
- tests/DisplayCore.Platform.Windows.Tests/RemoteMultiClientTests.cs
- tools/Test-RemoteWeb.cjs (state identity fixture)
- tools/Test-RemoteMultiClient.cjs
- docs/Remote-Control-Multi-Client-State-Fix.md

Pre-existing working-tree changes were preserved. No commit, push, package, tag, dependency addition, UI redesign, or version change.

## Physical acceptance

On 2026-10-11, after the transient phone reachability problem cleared, the user was asked to use the stable .local URL in iPhone Safari and a desktop browser, apply existing profiles alternately and repeat twice. The requested checks were: the other client stays Connected without false Reconnecting, both show the same Current profile within roughly two seconds, Applying clears promptly, actual monitors change correctly, and no re-pair is requested. The user replied "all works". Physical two-client acceptance is therefore PASS by user report, not an independently captured browser trace or measured physical timing. Exact Windows/Safari timings remain unmeasured.

The preceding counters-only network diagnostic recorded no matching phone TCP SYN/RST traffic during its collection window; no DisplayCore, firewall or network configuration change was made by that diagnostic. The user subsequently reported that connectivity recovered. The transient outage's root cause remains unproven.

Controlled physical DHCP/IP-change acceptance remains pending. The earlier observed address change alone does not prove same-session rediscovery or authentication survival. No intentional physical DHCP change was performed.
