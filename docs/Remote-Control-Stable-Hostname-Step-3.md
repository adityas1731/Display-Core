# Remote Control — Step 3: stable local hostname

Implementation and automated validation completed on 2026-10-11. Physical iPhone acceptance is pending; Step 4 DHCP manipulation has not been performed.

Current primary-QR restoration, configured port and new validation totals are recorded in [stable addressing implementation](Remote-Control-Stable-Addressing-Implementation.md); the original implementation report below is historical.

## Step-3 report

| Item | Result |
| --- | --- |
| Stable hostname | `displaycore-d5834c4f.local` (expected for this installation; a detected collision can select a persisted alternate) |
| Hostname source | First eight hexadecimal characters of existing persistent Remote Server ID; not IP, MAC, mutable machine name or a new launch ID |
| mDNS implementation | Haukcode.Mdns 1.0.21 packet codec plus DisplayCore's selected-interface IPv4 A-record publisher |
| Dependency added | Yes: Haukcode.Mdns 1.0.21, MIT, no transitive dependencies of its own |
| Kestrel bind | Selected validated Private physical LAN IPv4 only: currently `192.168.1.153:48721` |
| Primary browser URL | `http://displaycore-d5834c4f.local:48721` once hostname publication/resolution succeeds |
| Fallback URL | `http://192.168.1.153:48721` (diagnostic, separate browser origin) |
| QR / Open / Copy host | Same controller primary address: stable hostname when advertised; numeric fallback when discovery unavailable |
| Host-header validation | PASS — only configured installation hostname + actual port or current validated numeric listener origin; arbitrary hostnames denied |
| Origin validation | PASS — POST Origin must match the accepted request Host; IP and hostname origins cannot cross-submit |
| Cookie scope | Host-only; no Domain attribute, no `.local` cookie; HttpOnly, SameSite=Strict, `/api/v1` path and expiry unchanged |
| DHCP server rebind integration | PASS in simulated same-adapter address-change tests; actual DHCP change reserved for Step 4 |
| mDNS reannouncement | PASS in lifecycle/packet tests; old publication withdrawn before new bind, same persisted hostname reannounced at replacement IPv4 |
| Browser reconnect | PASS in Chromium simulated outage: same hostname origin, relative APIs, identity retained, automatic retry, no Pair request or numeric downgrade |
| One-time migration pairing | Yes, raw-IP and hostname are different origins; no cross-origin credential migration implemented |
| Security regressions | PASS for automated regression assertions; does not constitute proof against active LAN interception |
| Focused Remote tests | 156 passing (Debug/Release); includes existing pairing and new discovery tests |
| Discovery tests | 28 cases, included above; ordinary suites do not broadcast LAN advertisements |
| Live LAN smoke | PASS, explicitly opted in: temporary hostname resolves to selected IPv4; actual A-query response from IPv4:5353; unauthenticated state returns 401; hostile Host returns 403; real Chromium same-tab QR pairing, host-only cookie and authenticated reload succeed |
| Browser assertions | 119 passing across four mobile viewports, stable-hostname outage emulation and QR/code recovery regressions |
| Full Debug | 894 passing: Core 65 + Platform/Application 829 |
| Full Release | 894 passing: Core 65 + Platform/Application 829 |
| Debug / Release builds | Both successful, 0 warnings / 0 errors |
| git diff --check | PASS; pre-existing Git LF→CRLF conversion notices are not build errors/whitespace violations |

The production app remained exited during implementation and automated validation. The listed installation hostname was derived from a non-secret settings projection. A later physical Safari attempt reached the `.local` server but failed pairing; acceptance is still pending after the [same-tab QR recovery fix](Remote-Control-QR-Recovery-Fix.md). Live tests used a separate in-memory server identity, no production credentials and no display/profile mutations.

## Dependency decision

No existing mDNS dependency was present. Windows `DnsServiceRegister` was evaluated with an explicit interface index: its callback reported successful DNS-SD registration, but the custom hostname did not resolve in a live test. That backend was removed instead of treating service registration as successful hostname resolution.

[Haukcode.Mdns 1.0.21](https://www.nuget.org/packages/Haukcode.Mdns/1.0.21) was published in September 2026, targets .NET 8, and declares no dependencies. Package metadata identifies [source revision 9fe93c8](https://github.com/HakanL/Haukcode.Mdns/tree/9fe93c85b67949c1c9f8b114e24fe8d10870548c). The source and MIT license were inspected. This is a small, recently maintained project, not a guarantee of long-term support or protocol completeness.

Only its public packet encoder/parser is used. Its default advertiser is not suitable here: it opens multicast transport across multiple interfaces and lacks the required hostname conflict lifecycle. DisplayCore prevalidates packet framing, compressed names, record counts and lengths before invoking the decoder. Input is limited to 4 KiB and 64 questions/records; replies are restricted to the exact configured hostname and bounded in rate.

Lock changes add Haukcode.Mdns as a direct Platform dependency and a transitive App/test dependency, with the same content hash. Existing Remote/QRCoder-related lock changes predate Step 3 and were preserved. NuGet reported no known vulnerable packages for the Platform dependency graph on the validation date. This does not establish the absence of undisclosed vulnerabilities. The MIT notice is preserved in `THIRD-PARTY-NOTICES.md` and copied to build output.

## Network and publication lifecycle

Kestrel still uses `Listen(selectedIPv4, port)`; no wildcard HTTP listener, Public interface, VPN, tunnel or virtual-adapter fallback was added.

Windows mDNS reception uses a shared **UDP-only** `0.0.0.0:5353` socket because multicast reception requires it. It joins `224.0.0.251` on only the selected adapter. Every incoming datagram must have that adapter's `IP_PKTINFO` index and a private source in its subnet before decoding. Replies use a separate socket bound to the selected numeric IPv4:5353. The DNS socket cannot route HTTP requests or grant remote permissions. No firewall rules were changed.

The publisher performs three startup probes, detects conflicting A/AAAA claims, and yields rather than claiming a conflicting name. The controller saves deterministic `-2`, `-3`, etc. alternates before advertisement and reuses the persisted alternate on restart. Collision retries are bounded. Conflicts after startup also suspend publication and trigger persisted alternate recovery without disabling healthy numeric HTTP service.

Address records use a 120-second TTL and cache-flush bit; refresh is every 60 seconds. Withdrawal sends the actual A/NSEC records with TTL zero. Legacy one-shot unicast queries receive their original ID/question, no cache-flush class bit and a ten-second TTL. Only A is published; NSEC signals the absence of AAAA. Optional service browsing records are not needed for the critical hostname-resolution requirement and were not added.

The existing five-second network watcher continues to validate the selected adapter. Address loss, selected-network Public transition and Off withdraw publication and stop HTTP. Recovery on the same selected eligible adapter binds its replacement IPv4 and reannounces the same hostname. Another Ethernet/Wi-Fi/VPN appearing does not silently become the selected interface. No router, DHCP lease, network category or adapter configuration was changed during validation.

Publication failure leaves validated HTTP running, uses the numeric diagnostic fallback and displays “Local hostname unavailable. You can still use the current LAN address.” Failed publication retries after 30 seconds; runtime publication loss triggers recovery after five seconds. Startup also verifies that Windows can resolve the advertised hostname, not merely that a UDP send succeeded. This local check cannot prove that a router permits multicast to the phone: client isolation/filtering still requires physical acceptance.

## Browser and authentication

Existing paired devices may need to pair once after upgrading to stable local discovery. Future DHCP address changes should not require re-pairing.

Safari's cookie and localStorage naturally remain under the stable hostname origin. API requests remain relative `/api/v1/...`, with same-origin credentials. A transient network failure retains authenticated client state, disables Apply and retries every four seconds while visible. Visibility return also retries. The browser does not adopt a numeric IP or discover an alternate collision hostname automatically. A later genuine hostname collision can therefore require opening/pairing at the new hostname; this is distinct from an IP-only DHCP change.

mDNS is discovery, not authentication. The persistent Server ID, device verifier, explicit pairing, revocation, CSRF, request throttling and profile permission boundary are unchanged. Existing trusted-LAN HTTP limitations remain: mDNS/HTTP do not defend against an active on-LAN interceptor. No credentials, pairing tokens, codes or cookies were included in diagnostics or this report.

## Physical iPhone acceptance — pending

Device: iPhone 13 / Safari / reported iOS 27.0. Step 1 tests passed previously; these must be repeated for the new hostname origin, not inferred from that result.

1. Open the updated Debug app. Confirm desktop primary address is `http://displaycore-d5834c4f.local:48721` (or a collision alternate).
2. Pair once using the new QR. Confirm Safari hostname, visible profiles, correct Current profile and successful Apply.
3. Confirm the desktop lists the newly paired device; revoke it and verify Safari denies profile access. Pair again if continuing the lifecycle tests.
4. Turn Remote Control Off/On: connection lost while Off, returns without another pairing after On.
5. Close the normal window to tray: phone continues working.
6. Fully exit via tray: phone loses connection and listener/publication stop. Restart: same hostname, connection returns without another pairing.

Do not perform a real DHCP/IP change in this step. Step 4 will prove physical DHCP resilience separately.

No commit, push, tag, package, release/version change, mobile/desktop redesign or new Remote Control capability was performed.
