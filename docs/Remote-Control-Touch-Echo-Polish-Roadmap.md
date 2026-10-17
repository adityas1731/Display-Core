# Touch Echo polish and pending discovery roadmap

Historical implementation record. Current visible terminology is Slide to connect / mobile consent / desktop confirmation; see [Step 6 cleanup](Repository-Cleanup-Step-6.md). Protocol identifiers and the earlier evidence below are retained unchanged.

11 October 2026. Parts A–C and E are complete. Part D physical acceptance is PENDING. Per the ticket's sequencing, addressing changes have not started in this follow-up.

Subsequent explicit stable-addressing request superseded that continuation gate. QR now shares the primary .local address policy; see [stable addressing implementation](Remote-Control-Stable-Addressing-Implementation.md) for current state and validation. The addressing inventory below records the earlier raw-IP QR state.

## Touch Echo polish

| Requirement | Result |
|---|---|
| Mobile slider copy | PASS — Slide to connect; matching accessible slider label |
| Completion copy | Request sent; still waits for confirmation on the computer |
| Phone heading | Touch Echo, as specified in the ticket's preferred flow |
| Confirm matches Pair a new device | PASS in source — Confirm references RemotePairButton.Style directly |
| Filled accent treatment | Both actions reference the existing native AccentButtonStyle; no recreated positive-button template |
| Reject | Red danger treatment retained, equal-width action layout, dimensions inherited from native AccentButtonStyle |
| Physical Windows/iPhone appearance | PENDING, not inferred from source or emulated browser |
| Consent/security semantics | Unchanged; protocol, authority, expiry, persistence and networking files were not modified |

Important source finding: Pair a new device previously referenced DisplayCorePrimaryActionButtonStyle, whose normal state is neutral rather than filled accent. To satisfy both exact visual identity and the requested filled accent treatment, that single Settings action now references the already-existing AccentButtonStyle, and Confirm references the actual Settings button's Style. Its fill, foreground, border, corner radius, padding, font weight, focus, hover, pressed and disabled behavior are the native shared style, not an approximation. The earlier custom positive pairing style was removed. Reject retains its separate destructive template so it cannot become accent-colored on hover.

Desktop now shows Touch Echo, device name, browser, expiry, and after mobile consent: Connection request received / Confirm this connection? Confirm connection and Reject remain together. Confirm is disabled before mobile consent. Clicking Confirm does not dismiss the live admission before the phone's claim; rejecting follows the existing cancellation path. Device names remain plain text, not markup.

## Validation performed for this follow-up

| Check | Result |
|---|---|
| Focused consent | 24 passed, zero failures/skips |
| Focused Remote | 194 passed, zero failures/skips |
| Focused discovery | 45 passed, zero failures/skips |
| Browser | 211 assertions passed |
| Full Debug | 932 passed: Core 65 + Windows/Application 867 |
| Full Release | 932 passed: Core 65 + Windows/Application 867 |
| Existing Profile tests | Included in both full suites |
| Debug app build | Zero warnings/errors |
| Release app build | Zero warnings/errors |
| git diff --check | Passed; Git printed LF-to-CRLF notices, not whitespace failures |

Focused totals are subsets of the full Windows suite, not extra tests. Browser coverage includes partial reset, one completion, mobile-only waiting, desktop confirmation, cancellation, expiry, disconnect, responsive layouts, keyboard and reduced motion. Ordinary discovery tests simulate lifecycle/packets; the explicitly opt-in live LAN smoke was not enabled in this follow-up. Native dialog visuals and physical finger behavior are not validated by these tests. Read-only Windows CIM interface inspection initially needed sandbox escalation; the permitted read succeeded without changing networking.

## Addressing inventory — already implemented, not newly changed

| Item | Current finding |
|---|---|
| Persisted hostname | displaycore-d5834c4f.local |
| Persisted port | 48729, not the ticket's illustrative 48721 |
| Primary browser URL | http://displaycore-d5834c4f.local:48729 when advertisement succeeds |
| Current fallback IPv4 | 192.168.1.153, confirmed assigned to Wi-Fi by read-only interface inspection |
| Numeric fallback URL | http://192.168.1.153:48729 |
| Current QR host | Numeric fallback preferred by MainWindow.RemoteControl.cs; an earlier speed workaround, so Part J is still pending |
| Kestrel bind | Selected validated numeric Private LAN IPv4 only; no wildcard HTTP bind |
| mDNS backend | Existing Haukcode.Mdns packet codec and DisplayCore selected-interface publisher |
| New dependency this follow-up | No |
| Host validation | Exact configured hostname + port or current numeric listener origin; arbitrary Host rejected |
| Origin validation | POST and WebSocket Origin must match the accepted request origin exactly; no hostname/IP cross-submit |
| Cookie scope | Host-only, no Domain attribute; HttpOnly, SameSite=Strict, /api/v1 path; existing HTTP transport unchanged |
| Browser API addressing | Relative /api/v1 paths, same-origin credentials; same-origin WebSocket |
| Browser recovery | Visible retry every four seconds at the same origin; no numeric-address downgrade or credential migration |
| DHCP lifecycle | Existing five-second watcher validates the same selected adapter, withdraws old publication and stops old listener, binds valid replacement, reannounces persisted hostname |
| Collision handling | Bounded persisted alternate suffixes; hostname is not regenerated per IP/restart |
| Advertisement failure | Keeps eligible numeric listener and reports local hostname unavailable; publication retries |
| One-time migration | Existing paired devices may need to pair once after upgrading to stable local discovery. Raw-IP credentials/cookies are not transferred to .local. |
| Physical DHCP resilience | NOT PROVEN; no real address change performed |

This is a code/settings inventory, not a live listener success claim: production DisplayCore was closed during checks. Saved Enabled=true does not imply a running listener. The older Step-3 document contains historical port/test totals and QR behavior; the source currently prefers numeric QR bootstrap.

### Next engineering action after physical Touch Echo acceptance

Retain the existing stable-hostname/mDNS architecture rather than adding a second implementation. Restore QR bootstrap to the controller's primary address when hostname advertisement is available, keep truthful numeric fallback on discovery failure, and update the regression that currently requires numeric QR. Re-run the addressing/security regressions and prepare stable-origin one-time pairing. Investigate any .local loading defect if it recurs; do not silently ship raw-IP pairing while claiming DHCP-resilient browser origin. Stop before physical DHCP manipulation, as requested.

## Physical acceptance instructions — iPhone 13 / Safari / reported iOS 27.0

Use the rebuilt Debug app and a separate unpaired Safari context so existing trusted devices are preserved. Do not send codes, QR images, token links or cookies.

1. Pair using name and the current desktop PIN within its countdown. Verify Slide to connect and the correct PC name.
2. Drag partway and release. Verify smooth finger tracking and return to start without Request sent.
3. Slide fully. Verify Request sent and waiting for the computer; profiles remain unavailable before desktop confirmation.
4. Verify Windows immediately shows Connection request received for the correct device/browser.
5. Compare Confirm connection with Pair a new device: same accent fill, type, shape, size and interaction styling; Reject stays red. Source identity is proven, actual visual identity still needs observation.
6. Before a full mobile slide, verify Confirm is disabled. Do not attempt to bypass it; authority denial is covered by tests.
7. Click Confirm after a full slide. Verify pairing completes and only one trusted device appears.
8. In a fresh session, complete the phone slide then Reject on Windows. Verify no trust/device entry is created and the phone leaves the pending screen.
9. In another fresh session, allow the original countdown to expire while waiting. Verify both surfaces end the pending session.
10. In another fresh session, close the unpaired test tab while waiting. Verify the pending connection terminates rather than remaining confirmable.
11. Report only observed results. Automated replay/duplicate tests pass; repeated input must not create duplicate trusted devices physically either.

The live-session mobile and desktop consent requirements, cancellation, rejection, original expiry, stale-event rejection, replay defenses, disconnect behavior, credential issuance, revocation and throttling remain unchanged. HTTP is still unencrypted trusted-LAN transport; Touch Echo does not prove identity or protect against active interception.

No DHCP/network-category/router/firewall changes, transport/certificate changes, additional remote features, commits, pushes, tags, packages or version changes were performed. Addressing continuation is paused at the explicit physical acceptance gate, not marked complete.
