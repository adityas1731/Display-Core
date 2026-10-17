# Remote Control — hostname loading / address reply correction

2026-10-11. Physical Safari speed acceptance remains pending.

The user reports that opening the direct IPv4 address is quick while the stable `.local` QR address is slow. This points toward discovery rather than page delivery, but no physical phone packet trace or measured phone timing establishes the exact delay mechanism.

Inspection found that the publisher answered all address queries with its IPv4 A record and an NSEC record only in the Additional section. Even an explicit AAAA query therefore had no negative answer in the Answer section. [RFC 6762 section 6.1](https://www.rfc-editor.org/rfc/rfc6762.html#section-6.1) requires an authoritative negative response for a uniquely owned name with no IPv6 address, avoiding retries/timeouts; supplemental NSEC information accompanies positive replies.

Query replies now put both the current selected IPv4 A record and the negative AAAA NSEC record in the Answer section. This covers either order of IPv4/IPv6 questions, including queries combined in one packet or within the existing response-traffic limiter interval. Startup announcements, goodbye records, record TTLs and the interface-bound transport are unchanged.

The stable hostname, IPv4-only HTTP listener, private-network restrictions, authentication, QR/PIN alternatives, pairing expiry, device credentials and rate limits are unchanged. No additional listener, advertised IPv6 address, firewall rule or dependency was added. No production credential was read, modified or revoked.

Verification:

- Two packet regressions reproduced the former missing direct negative answer, then pass after the correction (normal mDNS and legacy unicast forms).
- Opt-in live LAN test: temporary in-memory installation; actual mDNS A and AAAA questions each receive IPv4 plus explicit negative AAAA answers within the 1.5-second test bound (2 ms each in the recorded run). Source address/port, question IDs and record contents are checked. These are Windows-side synthetic query timings, not physical Safari load timings.
- Same live test passes actual hostname QR pairing, host-only cookie acceptance and authenticated reload in Chromium. No profile Apply is performed.
- Full Debug and Release suites: 896 passing each (65 Core + 831 Platform/Application). Whitespace checks pass.

This addresses a demonstrated interoperability issue; it does not establish that every physical Safari delay is fixed. Reopen the rebuilt app and retry the stable hostname on the iPhone. Do not send pairing tokens, QR images, codes or cookies. Real DHCP resilience remains a separate acceptance test.

No commit, push, release, packaging, version, DHCP or firewall change was performed.
