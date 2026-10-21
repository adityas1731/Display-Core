# RC4.6 — stable Safari hostname interoperability patch

Date: 17 October 2026, Asia/Calcutta. Development candidate; not published. The first candidate failed physical acceptance.

## Scope and evidence

The user chose to retain the existing Safari/local-network system: no companion app, hosted coordination
service, router setup, origin change or repeated pairing after DHCP changes. The latest phone observation
was fast numeric HTTP access but a failing stable `.local` address.

An initial passive observation was inconclusive because DisplayCore had exited: neither HTTP nor its
publisher was present. After reopening, the publisher's selected-interface IPv4/IPv6 announcements were
visible. Six local calibration queries (A, AAAA and HTTPS type 65 over each discovery transport) received
replies in about 7–107 ms. These are PC controls, not phone latency measurements.

No matching phone query was established by the separate observer. Its executable does not necessarily
share DisplayCore's inbound firewall permission, so absence from that observer is **not** proof that the
phone did not transmit or that the extender dropped multicast. No firewall rules were changed to force
a result. Opt-in numeric-only EventSource diagnostics now run inside the actual publisher for the next
physical check; no HTTP or credentials are captured.

## Targeted routing improvement

Research: [RFC 6762 §5.4](https://www.rfc-editor.org/rfc/rfc6762.html#section-5.4) describes QU direct replies
and periodic multicast cache refresh. [§6.5](https://www.rfc-editor.org/rfc/rfc6762.html#section-6.5) requires
matching wildcard class queries. These protocol requirements informed the patch; they do not establish
the cause of every Safari failure.

Before: a cold QU lookup could have its requested unicast reply replaced with multicast once the last
announcement was at least 30 seconds old. That left its initial answer dependent on multicast delivery.

After:

- A QU-only query receives the direct unicast reply first, including after idle. If due, a separate
  multicast copy refreshes peer caches and preserves passive conflict observation. This deliberately
  adds a bounded direct copy to the cold-cache case rather than relying exclusively on multicast.
- A QM/mixed query retains multicast behavior. Legacy source ports retain their unicast ID/question and
  short TTL. Probe defense stays direct without a separate refresh chain.
- The send loop rechecks the multicast age before the optional copy, so a queue of cold clients does
  not trigger a redundant cache refresh for each client.
- Every reply packet, including the optional copy, has its own 100-ms budget interval. The reply queue
  remains bounded at 32 and coalesces by destination and ID. Existing periodic announcements are separate
  from this reply-loop budget, as before.
- QCLASS ANY (255), including its QU bit, now matches our owned Internet-class A/NSEC records. This is
  not permission to answer other hostnames or publish other DNS classes.

No shorter TTL, faster announcement flood, arbitrary resolver forwarding, subnet scan, new dependency,
UDP port, hostname, API route or service registration was introduced. The existing packet framing and
selected-interface/source restrictions remain unchanged.

This is an interoperability candidate addressing an identified routing weakness and a wildcard omission;
the unit test models loss of the optional multicast copy. It is not a reproduced physical packet-loss
experiment and must not be advertised as a proven cure for the user's Safari stall before acceptance.

## Changed production paths

- `RemoteMdnsReplies.cs`: direct reply plus optional cache-refresh destination; wildcard class matching.
- `WindowsRemoteDiscovery.cs`: send scheduling/recheck and opt-in query/reply events.
- `RemoteDiscoveryEvents.cs`: two numeric-only events under `DisplayCore-RemoteDiscovery`. Payloads contain
  address-family number, DNS type/class, or unicast/multicast indicator only. No names, addresses, packets,
  URLs, cookies, pairing material or device/profile information. Event-write failures are isolated.

HTTP still binds only to the selected validated Private physical IPv4. IPv6 remains a discovery transport,
not an HTTP listener. Stable identity, hostname persistence, mDNS withdrawal/reannouncement, numeric fallback,
Host/Origin validation and all pairing/CSRF/consent/claim/expiry/replay/revocation rules are unchanged.
No preferences or production credentials were reset. The existing 30-day device expiry is not extended.

## Validation

| Check | Result |
| --- | --- |
| Focused discovery tests | 83 passed, 0 failed/skipped |
| Opt-in selected-LAN IPv4/IPv6 reply + withdrawal/restart smoke | 4 passed, 0 failed/skipped; synthetic hostnames only |
| Full Debug | 1,023 passed: 65 Core + 958 Windows; 0 failed/skipped |
| Full Release | 1,023 passed: 65 Core + 958 Windows; 0 failed/skipped |
| Debug / Release builds | 0 warnings, 0 errors |
| Focused pairing/security/consent rerun | 64 passed; subset of full suite |
| Browser assertions | 491 passed: 275 + 38 + 112 + 66; synthetic Chromium, not physical Safari |
| `git diff --check` | PASS |
| Frozen RC4.5 | All six release-file hashes match baseline; HEAD/tag unchanged |

Nine new cases: six wildcard-class variants, two cold-QU routing variants (IPv4/IPv6), and one diagnostic
payload test. Five existing routing cases now assert direct vs cache-refresh destinations separately.
Existing invalid-name/class, interface/source, packet bounds, conflict, queue-capacity and lifecycle
coverage remains. The four live smoke cases are already in the full test inventory; their explicit
opt-in rerun is not an extra four tests added to the total.

Ignored local helpers/logs are under `artifacts/rc4.6-pairing-ui/`. Calibration and passive observers are
bounded and stopped after their window. Helper compilation/overload/file-lock mistakes were corrected;
they are not production-build warnings or evidence about the phone. No raw packet/HTTP capture was used
for the hostname observers. A final in-app EventPipe trace must also be stopped/detached after acceptance.

## Physical result and independent follow-up

The user reopened the Debug app containing the QU/wildcard patch and reported that the existing Safari
`.local` page **still did not render**. That candidate did not fix the reported problem. The user requested
no further repeated reload questions. No further physical test requests were issued for this follow-up.

The bounded in-app EventPipe trace contained six calibration queries and six replies, all inside the PC
control interval, and one PC HTTP control connection. There was no accepted phone query or phone HTTP
request in that window. Query events occur **after** interface/source/framing filters: this does not prove
that no phone packet arrived at Windows or identify the extender as the cause. Earlier numeric navigation
did reach HTTP promptly once connected. The current numeric-vs-hostname result separates hostname lookup
from application rendering; it is not evidence that every historical numeric-address failure had that cause.

A separate short-lived Windows DNS-SD API probe used a random synthetic hostname, explicit selected NIC,
and native buffers retained through the asynchronous callback. `DnsServiceRegister` reported success, but
Windows resolution failed and A/AAAA/HTTPS wire controls timed out. Deregistration completed successfully.
This alternative was **not integrated**: successful service registration alone is insufficient evidence of
a usable custom hostname. The production hostname, listener, credentials and network configuration were
not changed by the probe.

The follow-up found a second concrete interoperability defect: the sender configured only multicast
hop limit 255, leaving direct replies at the Windows unicast default of 128. [RFC 6762 §11](https://www.rfc-editor.org/rfc/rfc6762.html#section-11)
recommends 255 for unicast responses too. `ConfigureReplyHopLimits` now sets both unicast and multicast
limits on the sender. Two no-bind IPv4/IPv6 socket tests verify the actual OS option values. This is a
verified socket-configuration correction, **not a reproduced cause or a proven Safari fix**.

The packet parser's rejection of truncated multi-packet known-answer queries remains a separate protocol
candidate. It was not relaxed speculatively: proper support requires bounded deferred response and
known-answer handling, not merely accepting a flag. No trace here established that the phone sent one.

Initial follow-up builds: Debug was staged separately under `artifacts/rc4.6-pairing-ui/debug-candidate/`,
Release in its normal output. At that checkpoint the usual running Debug process was not overwritten.
The user subsequently explicitly authorized stopping Debug, applying the correction and reopening it;
the application step below supersedes that staged-only state. RC4.6 remains blocked on the unresolved
physical `.local` loading failure.

Follow-up validation: full Debug and Release each passed **1,025** tests (65 Core + 960 Windows), with
zero failures/skips. Both builds had zero warnings/errors. Focused discovery: 85 passed; selected-LAN
synthetic reply/withdrawal smoke: four passed (already included in the inventory, not four extra cases).
All 491 browser assertions passed again (275 + 38 + 112 + 66). `git diff --check` passed; Git emitted only
its existing LF-to-CRLF checkout notices. All six frozen RC4.5 hashes and HEAD/peeled tag matched baseline.
Logs are `artifacts/rc4.6-pairing-ui/hop-limit-*.log`. Neither synthetic browser nor local-LAN smoke is
physical Safari acceptance. No persistent service, firewall change, app termination or phone action was
used to obtain these validation results.

## Applied Debug restart and coexistence investigation

On the user's explicit instruction, PID 139612 was rechecked against the exact usual Debug executable
path and stopped. Only that process was stopped. The usual Debug project rebuilt with zero warnings
and zero errors (`applied-debug-build.log`). The app-output platform DLL and newly built platform DLL
have identical SHA-256 `968BB088A96E0C3D45B422646F5034F267555413FA87B44AA047C5014E4168DE`.
The same Debug executable was reopened as PID 143928 and owns the sole numeric HTTP listener
`192.168.1.152:48729`. It now contains the hop-limit correction; no staged executable or installed RC4.5
was substituted. No credentials, browser storage, hostname or pairing settings were changed.

Post-restart public GET controls (PC only): numeric root HTTP 200 in 31 ms; hostname with the selected
IPv4 forced through curl `--resolve` HTTP 200 in 2 ms; ordinary PC hostname root HTTP 200 in 179 ms.
These distinguish HTTP/Host validation from phone-side resolution; they are not phone render timings.

Read-only socket inventory found the existing Apple Bonjour service (`mDNSResponder.exe`, PID 6512),
plus other responders, sharing UDP 5353. A new direct-query control to the current selected IPv4 timed
out for A, AAAA and HTTPS, whereas matching multicast controls returned in 6–106 ms. Direct link-local
IPv6 controls returned in 2–99 ms. An independent temporary UDP echo control reported incoming NIC 5
for same-host IPv4 unicast, so the generic Windows loopback interface index does not itself explain
that comparison. These are still same-PC controls, not captured phone query delivery.

Apple's DNS-SD API was then tested through the already-installed System32 `dnssd.dll`, with a random
synthetic A record restricted to NIC 5. Registration and callback succeeded. Only multicast A lookup
succeeded; direct A and both negative-type controls timed out. The temporary DNS-SD connection was
deallocated and its test record withdrawn. **This prototype was not integrated.** The result does not
justify claiming that selecting Bonjour instead of the managed publisher fixes the issue. Bonjour
was not stopped, reconfigured, installed or updated. No extra production dependency was added.

Relevant protocol warning: [RFC 6762 §15.1](https://www.rfc-editor.org/rfc/rfc6762.html#section-15.1)
describes unicast delivery limitations when multiple responders share the port. Coexistence is therefore
an evidence-backed investigation candidate, but the actual Safari failure has not been causally traced
to a particular responder. Do not turn correlation or local synthetic results into physical acceptance.
The user requested no more reload requests until the underlying failure is identified; none were made
for these controls. RC4.5 remains frozen and the Safari failure remains open.

## Prior physical handoff (failed candidate; retained for context)

Use the usual Debug executable and the existing paired
`http://displaycore-d5834c4f.local:48729/` tab. Do not pair again or clear Safari data to test this patch.
First verify a prompt load, then background/return and cold/extended-idle recovery. An accepted DNS query
and sent reply still do not prove receipt or render on the phone. If no accepted query appears, distinguish
wrong source/interface rejection, OS/browser resolution and actual LAN delivery before changing more code.

RC4.5 remains frozen. No commit, push, version change, package, tag, release action, UI redesign or network
configuration change was performed.
