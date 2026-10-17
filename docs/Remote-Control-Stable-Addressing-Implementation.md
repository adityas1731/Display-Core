# Stable .local addressing — implementation follow-up

11 October 2026. Implementation and automated validation complete. Physical DHCP/IP-change acceptance was not performed.

## Result

| Requested field | Result |
|---|---|
| Stable hostname | displaycore-d5834c4f.local, read from existing persisted Remote settings |
| Primary address | http://displaycore-d5834c4f.local:48729 when discovery succeeds |
| QR URL | http://displaycore-d5834c4f.local:48729/pair; no token, PIN, query or fragment |
| Copy/Open address | The same controller primary address used by QR |
| Numeric bind/fallback | Selected validated Private LAN IPv4; persisted selection 192.168.1.153:48729 |
| mDNS implementation | Existing Haukcode.Mdns 1.0.21 codec plus WindowsRemoteDiscovery selected-interface A/NSEC publisher |
| Dependency added this follow-up | No |
| Host validation | PASS — configured installation hostname + actual port or selected numeric listener origin only; arbitrary Host rejected |
| Origin validation | PASS — accepted request origin must match POST/WebSocket Origin; hostname and diagnostic IP cannot cross-submit |
| Cookie | Host-only, no Domain attribute; HttpOnly, SameSite=Strict, /api/v1 path unchanged |
| One-time re-pair | Required when moving the phone from raw-IP origin to .local; no cookie/token migration |
| Future IP-only transition | Same persisted hostname/origin retained; simulated DHCP tests pass, physical Safari proof pending |
| Debug tests | 935 passed: Core 65 + Windows/Application 870; zero failures/skips |
| Release tests | 935 passed: Core 65 + Windows/Application 870; zero failures/skips |
| Focused Remote | 197 passed |
| Focused discovery | 48 passed |
| Focused Touch Echo | 24 passed |
| Browser assertions | 211 passed |
| Isolated live selected-LAN smoke | Passed: temporary hostname resolves, actual A/AAAA-negative replies, hostile Host denied, unauthenticated state denied, browser pairing/reload with host-only cookie |
| Final Debug build | Zero warnings/errors |
| Release build | Zero warnings/errors |
| git diff --check | Passed |

48721 is the ticket's example/default. This installation already uses 48729; the configured port was preserved. The numeric bind field is the configured validated target, not a claim that the production listener was running during the final report. The application remains stopped after the user-approved rebuild.

## What changed

The hostname persistence, mDNS advertisement, watcher rebinding, primary Copy/Open address and strict Host/Origin validation were already implemented. The pairing QR alone preferred `FallbackAddress` for a previous loading-speed workaround, giving newly paired phones a DHCP-dependent numeric browser origin.

RemoteControlController now exposes PairingUrl using its existing Address policy. MainWindow.RemoteControl generates the QR through that policy rather than independently choosing the numeric fallback. QR and Copy/Open therefore share one origin decision. Healthy publication uses .local; unavailable discovery uses the eligible numeric listener with the existing accurate discovery warning. No listener means no pairing URL.

Production changes:

- src/DisplayCore.Remote/RemoteControlController.cs — centralize primary pairing URL selection.
- src/DisplayCore.App/MainWindow.RemoteControl.cs — remove raw-IP QR override.

Test changes:

- tests/DisplayCore.Platform.Windows.Tests/RemoteDiscoveryTests.cs — replace numeric-QR requirement with stable-origin QR; assert unchanged QR origin across simulated IPv4 replacement; add reported/exception discovery-failure fallback and recovery cases; reject URL issuance after Public transition/Off.

No authentication, CSRF, rate-limit, authority, Touch Echo, credential, revocation, browser, network-category, transport or style implementation was changed in this follow-up. Existing dirty-tree work was preserved. Profile tests are included in the full suites. Focused totals and the opt-in smoke are subsets/reruns, not extra additions to 935.

## Existing discovery/security behavior retained

The hostname is derived from the first eight non-secret hexadecimal characters of the persistent Remote Server identity, persisted and reused across restart, DHCP and reconnect. Detected genuine collisions select a bounded persisted alternate suffix; an IP change alone does not rename it.

Kestrel remains `Listen(network.Address, port)`, only on the selected eligible Private physical IPv4. Public, WARP, VPN/tunnel and virtual adapters are excluded by the network catalog. No wildcard TCP/HTTP bind was added. Windows mDNS uses an existing shared UDP-only 0.0.0.0:5353 receiver because multicast reception requires it; membership and incoming packet-interface/subnet checks constrain it to the selected LAN. Replies bind selected numeric IPv4:5353. This discovery socket cannot dispatch HTTP or issue trust.

The existing five-second watcher revalidates the selected adapter. Address loss, Public transition, Off or shutdown withdraw publication and stop the HTTP listener. A valid replacement on that same adapter rebinds numeric HTTP and reannounces the same saved hostname. A different adapter is not silently adopted. Startup probes, cache-flush records, TTL-zero withdrawal, refresh and explicit negative IPv6 responses remain unchanged. Publication failure does not crash eligible numeric HTTP; the desktop accurately says the local hostname is unavailable and retries publication.

Browser fetch paths remain relative `/api/v1/...`, with same-origin credentials and no resolved IPv4 embedded. WebSocket URLs derive from the page origin. Visible browser retry stays on the same origin; it does not migrate cookies, fall back to another host, or silently pair another device. Raw-IP cookies/localStorage and .local cookies/localStorage are separate. Existing paired devices may need to pair once after upgrading to stable local discovery.

mDNS is discovery only, not authentication. Mobile slide and PC confirmation for the same live session remain mandatory. HTTP is still unencrypted trusted-LAN transport, including its existing active-interception limitation. No encryption or physical DHCP-resilience claim is made.

## Build interruption and recovery

Two initial Debug build attempts could not replace DLLs held by background DisplayCore PID 63156; each reported 20 MSB3026 retry warnings and four MSB3027/MSB3021 file-copy errors. The user first reported exiting, but Windows still showed that exact process alive. After explicit permission to stop only that process, its executable path was verified and it was terminated. The final Debug build succeeded with zero warnings/errors. Release built cleanly throughout. Git's existing LF-to-CRLF notices are not whitespace failures or compiler warnings.

No unrelated process was terminated. The production application was not relaunched, no production pairing/device records were changed by tests, and no actual profile/monitor operation was performed. The live smoke used an independent in-memory identity, ephemeral port, temporary hostname and synthetic profile facade, then withdrew/stopped it.

## Next user step — not DHCP testing

Open the rebuilt Debug executable. If local hostname publication succeeds, the Settings primary address and QR should both use displaycore-d5834c4f.local:48729. Pair the iPhone once at that hostname using name, PIN, Slide to connect and desktop Confirm. Preserve existing cookies; do not attempt to transfer raw-IP credentials. If hostname discovery is unavailable, investigate the reported discovery failure before treating a numeric fallback pairing as stable-origin acceptance.

Confirm physical hostname loading, profiles and Apply before separately authorizing the real DHCP/IP-change acceptance test. Automated simulated rebinding and local Chromium smoke do not prove physical iPhone DHCP recovery. No DHCP/router/firewall changes, UI redesign, added remote features, commits, pushes, packages, tags or version changes were performed.
