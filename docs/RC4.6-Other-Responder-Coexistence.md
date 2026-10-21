# RC4.6 UDP 5353 coexistence

18 October 2026. Temporary synthetic hostnames and sockets on the selected Private
LAN only. No application was uninstalled, no other application stopped, and no
network, firewall, credential or RC4.5 configuration was changed. The authorized
Debug instance was closed for the socket experiments.

## Reproduced and fixed

The built-in startup probe requested unicast defense (QU). With an unrelated
specific-address socket bound first, a cooperative simulated defender's unicast
conflict response went to that socket instead of DisplayCore. The wire regression
failed before the correction: Expected Conflict / Actual Announced. It passes
after switching the startup probe to multicast defense (QM). Existing shared
multicast reception then observes the conflict even with that first specific
socket. The production change affects only the startup probe's question class.
See RFC 6762 section 15.1 on shared-port unicast delivery.

## Actual socket matrix

| Other shared socket | Startup order | Multicast discovery | Direct unicast query |
| --- | --- | --- | --- |
| Wildcard | Before DisplayCore | Pass | Pass |
| Wildcard | After DisplayCore | Pass | Pass |
| Selected IPv4 | After DisplayCore | Pass | Pass |
| Selected IPv4 | Before DisplayCore | Pass | Blocked: delivered to other socket |

The last result is deliberately retained as an unresolved product limitation.
The characterization test asserts both the client timeout and receipt of that
same synthetic query by the other socket. Its green diagnostic result is **not**
acceptance of direct-query coexistence. It also independently verifies that
multicast discovery continues working in that combination.

Socket tests use the actual UDP 5353 endpoint and Windows delivery behavior; this
is not a mocked socket model. They do not establish physical Safari performance.
The earlier ephemeral-port probe found the same first-specific-socket behavior.

## Boundary and remaining requirement

Bonjour has a known shared registration API, which DisplayCore already uses.
There is no general API for registering a hostname with an arbitrary unrelated
application. Ordinary Winsock sockets cannot force another process to forward
the private unicast queries it receives. Renaming the host, shortening a timer,
or changing HTTP authentication does not change that packet delivery.

Therefore the requested universal guarantee (any other application, no uninstall,
no numeric fallback) remains unmet for the first-bound exact-address case. No
driver, raw packet capture, port takeover, application termination or service
installation was introduced as a hidden workaround. A complete solution for
that case requires cooperation with the owner or a separately designed shared
discovery service; installing another independent listener alone is insufficient.

## Verification

The new wire conflict regression passes after failing before the fix. All four
socket characterization rows produce the results above. Debug platform suite:
1,016 passed, including these explicitly diagnostic cases; Core: 65 passed.
Both Debug/Release app builds have zero warnings/errors. Installed RC4.5 and all
six frozen release hashes match their earlier values. Diff whitespace passes.

Release also passed all 1,016 platform cases plus 65 Core. Total per configuration:
1,081 passing test/characterization cases. Tests use coexistence and real-absence
opt-in flags; the earlier Bonjour-only service tests are not claimed to have run
against an uninstalled Bonjour. Debug reopened as PID 72736 after the temporary
competitor sockets were disposed. No phone reload or pairing test was requested.
