# Remote Control — idle `.local` loading correction

2026-10-12. Implementation and automated validation complete; physical iPhone loading after 2–4 hours idle remains to be confirmed.

Acceptance update, 2026-10-17: the user confirmed that the previously problematic `.local` Safari connection now works after extended inactivity on the development build. This closes the historical development-build idle check below; it is not packaged-installer acceptance. Original diagnosis and measurements are retained.

## Diagnosis and limits of the evidence

The user reports that Safari takes several minutes to open the stable `.local` address after a few hours idle, while the numeric LAN address opens promptly. The laptop has not slept. This isolates the reported difference to hostname discovery/resolution rather than a generally unavailable HTTP listener. Earlier Windows-side checks returned the numeric page in 58 ms, but those checks are not phone measurements.

Inspection and isolated regression tests establish concrete responder defects:

- Discovery listened only on IPv4 UDP, despite selected Wi-Fi having link-local IPv6. A query over IPv6 multicast for a temporary test hostname timed out before the fix.
- The responder globally discarded every query within 100 ms of another reply. Three independent clients querying simultaneously lost replies before the fix; a reply to one unicast destination cannot satisfy the other clients.
- Only A, AAAA and ANY questions were answered. Tests for HTTPS, SVCB, TXT and SRV questions returned no reply. For a uniquely owned hostname, nonexistent records require an explicit negative answer, not silence. See [RFC 6762 §6.1](https://www.rfc-editor.org/rfc/rfc6762.html#section-6.1).
- A mixed QU/QM packet was routed using only the first matching question, and QU replies were always unicast even after the multicast record had aged beyond a quarter TTL. The corrected policy considers every matching question and refreshes cold peer caches as described in [RFC 6762 §5.3/5.4](https://www.rfc-editor.org/rfc/rfc6762.html#section-5.4).

These are demonstrated implementation defects consistent with cold-cache discovery trouble. No physical iPhone DNS packet trace was captured, so this report does not assert which defect caused its particular five-minute stall or that the hours-long physical acceptance has already passed.

## Changes

`src/DisplayCore.Platform.Windows/Remote/WindowsRemoteDiscovery.cs` now publishes and answers on IPv4 and, when available, selected-interface link-local IPv6 mDNS transports. Each receiver joins only the selected eligible Private physical LAN interface; packet-info interface and peer scope are checked. IPv6 peers must be link-local, not global, ULA, mapped IPv4, multicast or loopback.

This is UDP discovery only. It still advertises the selected numeric IPv4 A record and negative records; it does not advertise an IPv6 HTTP endpoint or bind Kestrel to `::`/`0.0.0.0`. The stable hostname, HTTP listener, port, Host/Origin validation and browser origin are unchanged. Probes, announcements and TTL-zero withdrawal are sent on both discovery transports. Transport errors follow the existing discovery-failure/fallback path; IPv4-only networks retain IPv4 discovery.

New `src/DisplayCore.Platform.Windows/Remote/RemoteMdnsReplies.cs` provides:

- A bounded 32-entry pending reply queue, with duplicate coalescing by destination and legacy query ID.
- The existing global ten query-replies-per-second ceiling, applied by pacing queued replies rather than discarding distinct clients during ordinary bursts.
- Explicit negative NSEC replies for absent record types at the exact owned hostname, with no forwarding or responses for other names/classes.
- Mixed-question and cold-cache multicast routing. Legacy replies retain their original query ID, question, ten-second TTL and no cache-flush flag.

New `tests/DisplayCore.Platform.Windows.Tests/RemoteDiscoveryIdleTests.cs` adds 18 cases covering transport scope, routing, negative records, bounded/coalesced reply queues, concurrent clients and opt-in live discovery/withdrawal/restart.

No UI, browser code, dependencies, network settings, firewall rules or persistence schema changed. No production credentials were inspected or modified. Authentication, CSRF, consent, desktop confirmation, expiry, replay protection, revocation and Step-5 admission hardening remain unchanged. Source hashes for the authority, HTTP server, controller, consent admission, browser consent implementation and security regression tests match their pre-change values.

## Verification

- Before-fix live tests: both IPv6 discovery and simultaneous-client rows timed out. Saved in `artifacts/remote-idle/idle-discovery-before.trx`.
- Before-fix negative-record tests: HTTPS/SVCB/TXT/SRV failed; existing AAAA passed. Saved in `artifacts/remote-idle/idle-negative-records-before.trx`.
- Final selected-LAN discovery run: 74 passing discovery cases, including four live rows. Temporary random hostnames only; no production pairing or profile Apply.
- Final IPv6 transport timings: A 15 ms, AAAA 106 ms, SVCB 108 ms, HTTPS 108 ms. Every reply contained the selected IPv4 A plus NSEC, never an advertised IPv6 endpoint. These are Windows synthetic network timings, not Safari timings.
- Three simultaneous IPv4 unicast clients received replies without retransmission.
- Actual multicast TTL-zero A/NSEC withdrawal and same-hostname discovery restart passed on both transports.
- Full Debug: 981 passed (65 Core + 916 Platform/Application), zero failed/skipped.
- Full Release: 981 passed (65 + 916), zero failed/skipped.
- Browser: 275 phone-page assertions + 38 multi-client assertions = 313, all passing. Chromium/synthetic backend checks, not physical Safari acceptance.
- Full Debug and Release builds: zero warnings, zero errors.
- `git diff --check` and explicit whitespace checks for changed/new source pass; existing Git LF-to-CRLF notices are not compiler warnings.
- The discovery library copied into the usual Debug app matches the final compiled library by SHA-256.

Final evidence is under `artifacts/remote-idle/idle-discovery-verified.trx` and `idle-verified-debug*.trx` / `idle-verified-release*.trx`.

Updated executable: `C:\Project\Monitor\src\DisplayCore.App\bin\Debug\net8.0-windows10.0.19041.0\win-x64\DisplayCore.exe`.

## Physical follow-up

Open the rebuilt Debug app and keep the existing paired Safari origin `http://displaycore-d5834c4f.local:48729`. Do not clear Safari data, revoke devices or re-pair. Check immediate load, then repeat after the usual 2–4-hour idle interval. If a stall persists, collect discovery-specific evidence during that stall rather than masking it by changing credentials or switching the primary origin to a numeric IP.

No commit, push, package, tag, version change or physical DHCP-change test was performed.
