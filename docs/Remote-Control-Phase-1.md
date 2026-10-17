# Remote Control — Phase 1 review

Implementation is local, uncommitted and unreleased. Remote Control is Off for a new installation. Physical phone acceptance remains required before calling Phase 1 complete or including it in an RC.

Follow-up: [Network configuration / startup fix](Remote-Control-Network-Startup-Fix.md) records the actual Public-Wi-Fi root cause, structured diagnostics/retry changes and updated validation. Its results supersede the original test counts below. The real-bind test now requires an actual Windows Private physical LAN rather than a synthetic trust flag.

## Architecture and existing safety

The desktop composition root owns the in-process Kestrel listener and network watcher. Settings is the only desktop surface; no navigation page was added. Closing to tray leaves the process and listener alive. Normal application exit disposes the controller and Kestrel before existing background services; process termination cannot leave an independent server process.

The only remote mutation path is:

`RemoteServer → RemoteProfileFacade → ProfileCommandService → DisplayProfileService → WindowsDisplayProfileApplier`.

The existing engine retains fresh discovery, persistent display identity checks, profile/topology validation, native validation, rollback-baseline capture, Windows apply, bounded post-apply verification, rollback and wallpaper convergence. Local Profile Apply does **not** use the display-settings provisional confirmation dialog; remote Profile Apply retains those semantics. No second display engine was added.

`DisplayMutationCoordinator` is shared by remote/main-window/tray/hotkey Profile Apply, desktop layout/primary changes, display-settings transactions, brightness and display recovery. A provisional desktop settings change keeps its lease until Keep or Revert completes, including timeout rollback. Overlapping mutations return Busy; unrelated reads and profile editing are not globally locked. Remote Apply is Busy while background activity is paused. A phone disconnect does not cancel an owned Windows transaction. Server shutdown cancellation still uses the existing engine's post-mutation rollback path.

## Listener and network boundary

Only `http://<explicitly-selected-private-IPv4>:<configured-port>` is bound, using HTTP/1 Kestrel's [explicit-IP endpoint configuration](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/endpoints?view=aspnetcore-8.0). Default port: **48721**. There is no wildcard, IPv6, public/WAN, URLACL, UPnP, NAT traversal, relay, router configuration, mDNS or random-port fallback.

The Windows catalog requires an active Wi-Fi/Ethernet interface, a physical PCI/USB adapter reported by WMI, and a connected [Windows NLM Private network](https://learn.microsoft.com/en-us/windows/win32/api/netlistmgr/ne-netlistmgr-nlm_network_category). Virtual/tunnel/VPN descriptions, Public/domain categories, unknown classifications and ambiguous network categories are excluded. Only RFC1918 IPv4 and prefixes /8–/30 are eligible. Multiple choices require desktop selection. The selected adapter ID and address are saved; a single new private address on that same adapter is accepted after DHCP. Another adapter is never selected automatically.

Every request also requires a peer in the selected subnet (loopback clients may be used for local tests), the exact literal IP/port Host, and the expected HTTP scheme. Forwarded headers are not trusted. A five-second watcher stops an unavailable/untrusted selected interface or restarts the same adapter at its new address, updating the displayed URL. Disable invalidates request admission immediately, before asynchronous listener draining or settings persistence.

Windows Firewall is not changed. Allow DisplayCore on **Private networks only** if a phone cannot connect; also check Wi-Fi client isolation. Never port-forward this port. A successful desktop listening status does not prove inbound phone reachability.

## Pairing, authentication and authorization

- Only a desktop Pair action creates a session. There is no HTTP start-pairing route.
- QR bootstrap uses a random **256-bit** one-time secret in `/pair#token=…`; the browser clears the fragment immediately. It is not in HTML, persistence or request logs.
- The six-digit fallback shares the same 60-second expiry. Five failures globally invalidate the session. Success, Cancel, disable and listener restart invalidate it too. Expiry is enforced on every exchange; desktop/watch cleanup clears expired session references. Managed strings are not claimed to be securely zeroized from RAM.
- Successful exchange creates a random device ID and an independent 256-bit credential. Only its SHA-256 verifier is saved. Comparisons are constant-time. Device name, browser/platform summary, pairing date and last seen are metadata, never identity. Credentials expire after 30 days.
- Cookie: HttpOnly, SameSite Strict, host-only, `/api/v1` Path, 30-day expiry; intentionally not Secure because this phase uses HTTP. It is never copied into browser localStorage.
- Every privileged request authenticates a current, unexpired, non-revoked device. Its only permissions are `RemoteProfilesRead` and `RemoteProfilesApply`.
- Every authenticated POST additionally requires the exact expected Origin and a credential-derived CSRF token. The bootstrap pairing POST requires exact Origin plus the one-time desktop pairing material instead of an existing authenticated session.
- Revoke changes authorization immediately and persists it; persistence failure disables authentication and stops the listener. Already-authorized in-flight Windows operations may complete safely; revocation is not a forced mid-mutation abort. Logout revokes that browser only.

## Allowlisted API

| Route | Access / result |
| --- | --- |
| GET `/api/v1/public/info` | Installation's random server ID and PC name only; no profiles |
| POST `/api/v1/pair` | Complete an already-open desktop session; bounded strict JSON |
| GET `/api/v1/me` | Authenticated device ID/name, server ID, CSRF token and two fixed permissions |
| GET `/api/v1/state` | Current exact matching profile or Custom, and minimal saved profiles |
| GET `/api/v1/profiles` | Stable profile ID/name/display count/current flag only |
| POST `/api/v1/profiles/{id}/apply` | Existing profile Apply and structured real result |
| POST `/api/v1/logout` | Revoke this browser credential |

All other method/route combinations are denied. There are no create/edit/delete, display-setting, wallpaper, filesystem, log, shell, process, generic command or application-service dispatch endpoints. Current recognition uses fresh trusted display identities and canonical topology including rational refresh rates, never names or “last applied.” If no unique exact match exists, the UI shows Custom. Responses distinguish success, validation rejection, apply failure, verification failure, successful/failed rollback, busy and missing profile; internal diagnostics and stack traces are not returned.

CORS is absent. Static assets and API responses receive restrictive same-origin CSP (including frame-ancestors none), nosniff, no-referrer and no-store. Profile/device strings use JSON and DOM textContent, not HTML interpolation. All HTML/CSS/JS is embedded and works without Internet assets. There is no service worker/PWA/offline-cache claim.

Limits: pairing five requests/minute globally; authentication failures ten/minute per peer and one hundred/minute globally; Apply five/ten seconds per device; total requests 180/minute per peer. Rate-limit state is bounded to 256 keys. Kestrel additionally bounds bodies to 4 KiB, headers to 8 KiB and concurrent connections to 32; pairing's reader enforces its own body bound and rejects unknown JSON properties. Compact local REMOTE events record IDs/results, never bodies, raw cookies, pairing secrets, bearer secrets or CSRF values. Request logging providers are disabled. Existing local engine diagnostics remain available.

## Persistence and dependency review

`%LOCALAPPDATA%\DisplayCore\remote-control.json` follows existing per-user JSON persistence: schema validation, 256 KiB bound, temporary durable write and atomic replace with backup. It contains the server ID, enabled preference, adapter/address/port and device metadata/hash records. Malformed/unavailable settings fail closed; backups are not silently used to restore old authorization. Turning Off retains device records. This is not protection against a malicious local administrator or compromised user account.

New `DisplayCore.Remote` targets net8.0 and uses the ASP.NET Core shared framework. Application contains the portable coordinator/persistence contracts; Platform.Windows implements JSON storage and LAN classification; App owns composition/UI/lifetime. Framework-dependent development builds now require ASP.NET Core 8 as well as .NET 8. A later self-contained publish must carry that framework's runtime and licenses; installer/runtime packaging was **not** changed or tested here.

One direct QR dependency was added: [QRCoder 1.8.0](https://www.nuget.org/packages/QRCoder/1.8.0), MIT, using its managed PngByteQRCode renderer. Its selected NuGet target also brings **System.Drawing.Common 6.0.0** and **Microsoft.Win32.SystemEvents 6.0.0** transitively, although this implementation does not call GDI+/System.Drawing renderers. These are visible in reviewed lock files; no claim of zero transitive dependencies is made. NuGet's advisory check reported no vulnerable packages in the Remote or full App project at validation time. Review the legacy unused drawing dependency/runtime footprint again before packaging. No web framework, npm app dependencies or CDN was added.

## Changed files

New files:

- Application: `Displays/DisplayMutationCoordinator.cs`, `Remote/RemoteContracts.cs`.
- Remote project: `DisplayCore.Remote.csproj`, `RemoteAuthority.cs`, `RemoteNetwork.cs`, `RemoteRateLimits.cs`, `RemoteServer.cs`, `RemoteProfileFacade.cs`, `RemoteControlController.cs`, `Properties/AssemblyInfo.cs`, `Web/index.html`, `Web/app.css`, `Web/app.js`, `packages.lock.json`.
- Platform.Windows: `Persistence/JsonRemoteControlStore.cs`, `Remote/WindowsRemoteNetworkCatalog.cs`.
- App: `MainWindow.RemoteControl.cs`.
- Tests: `RemoteControlTests.cs`; browser validation: `tools/Test-RemoteWeb.cjs`; this report.

Modified: solution registration; App/platform/test project references and corresponding lock files; App composition and Settings XAML; MainWindow display mutation ownership; ProfileCommandService shared gate/source; BackgroundUtilityController recovery gate.

The unrelated diagnostic ZIP and `docs/performance/` were left untouched. No commit, push, tag, release, version change, installer modification, firewall rule or packaging operation was performed.

## Validation and remaining acceptance

Final automated verification on 2026-10-10:

- Debug and Release builds each succeeded with **0 warnings and 0 errors**.
- Full Debug and Release suites each passed **814 tests** (65 Core + 749 Platform.Windows), with 0 failures and 0 skipped tests. These include **76 Remote Control cases** alongside the existing profile/display transaction suites.
- Locked-mode restore succeeded. NuGet advisory checks for Remote and the full App project reported no vulnerable packages. `git diff --check` passed.
- Authorization/pairing/CSRF/revocation/network/lifecycle/result/concurrency tests include a real private-IP Kestrel bind/no-wildcard/stop check and a read-only Windows adapter classification check.
- `tools/Test-RemoteWeb.cjs` passed **64 browser assertions** at 320×568, 375×667, 390×844 and 430×932, including light/dark, QR/code pairing, safe text, current state, pending/duplicate taps, CSRF on Apply, success, rollback failure, revocation and disconnect/manual retry. It uses headless Chromium and a loopback-only mock API with fake profiles; it does not validate physical mobile Safari/Android or mutate Windows.

Physical iPhone/Android validation has **not** been performed. The installed application initially intercepted the new Debug build through the existing single-instance guard, so desktop visual verification also requires exiting that installed instance and opening the new build. Do not mistake the installed RC for this implementation.

Manual acceptance, on a trusted Private LAN:

1. Exit the installed DisplayCore tray instance; run the new local build. Open Settings → Remote Control, select the intended LAN address and enable it.
2. On an unpaired phone/browser, open the URL. Confirm no profile names/data or Apply access before pairing.
3. Start desktop pairing; scan the QR or enter the code and device name. List profiles and Apply a non-current saved profile. Verify actual Windows topology and desktop DisplayCore update; Apply another profile.
4. Revoke the phone on desktop. Confirm it immediately loses privileged read/apply access; also check expiry, Cancel and reuse of a QR/code.
5. Pair again; restart DisplayCore and check that the device is retained. Close to tray and verify the listener remains; turn Off and verify it is unreachable; fully exit and verify the port is closed.
6. Exercise cable/Wi-Fi disconnect/reconnect, DHCP address changes, multi-adapter selection and occupied port. Confirm no fallback adapter/port or unexpected Windows mutation.

HTTP is **not confidential or resistant to active LAN MITM, credential interception, server impersonation or address-reuse attacks**. The server ID is a continuity hint, not cryptographic server authentication. Cookies are IP-host scoped: a new DHCP URL may require explicit pairing in that browser even though the server ID and existing device verifiers remain unchanged. Browser emulation does not establish iOS/Android compatibility. Denial of service by an on-LAN attacker, local account compromise and administrator compromise are outside this phase's demonstrated protection. Never deploy this over an untrusted/Public/shared LAN or expose it to the Internet.
