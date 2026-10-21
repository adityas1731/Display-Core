# RC4.6 return-address cache race

18 October 2026. The user confirmed that a phone paired at the stable hostname
worked after manually changing Windows from .152 to .169, then stalled temporarily
after restoring automatic DHCP (.152). The earlier .152 inspection occurred after
that restoration and did not invalidate the user's .169 observation.

## Reproduced application defect

Bonjour registration succeeded for a new address while Windows GetHostAddresses
still returned the previous address. WindowsRemoteDiscovery checked that cached
answer immediately after registration. On mismatch it withdrew the valid new
record and returned BonjourResolutionUnavailable. The controller then postponed
the next advertisement attempt using its 30-second discovery retry deadline.
Withdrawing the record removes the announcement needed to update other caches.

An isolated selected-interface synthetic-host experiment reproduced the cache
behavior: the first registration resolved to .152, but immediately registering
.153 under that same synthetic name still resolved to .152. No adapter address,
HTTP listener, production hostname, phone state or credential was changed.

The production-path regression then seeded an old synthetic address, withdrew it,
and called WindowsRemoteDiscovery.AnnounceAsync with the actual validated adapter
address. Before correction it failed at Expected Announced / Actual Unavailable,
reason BonjourResolutionUnavailable. This is a reproduced app defect rather than
an inferred Safari cache diagnosis.

## Correction

Native publication now relies on Bonjour's successful registration callback,
without using a potentially stale OS resolver result as a reason to withdraw it.
The existing validation of the selected physical Private adapter, native error
and conflict handling, later daemon-failure monitoring, single-responder policy,
withdrawal and numeric-only Kestrel binding remain in place.

After correction the regression passes and observes an actual multicast A record
for the replacement address with the cache-flush bit set within its four-second
receive deadline. An initial post-fix probe expecting an immediate legacy unicast
reply timed out; the final test explicitly checks the unsolicited replacement
announcement, rather than treating that query response as equivalent evidence.
Other native direct-query and withdrawal coverage remains separate.

This fixes a demonstrated source of delayed recovery. The actual phone exchange
from the reported failure was not recorded, so it does not establish that this
was the only cause of every observed Safari delay. No user reload, pairing reset,
network change or cache-clearing step was requested during this investigation.

The first full Debug run had one additional test failure: a direct-query fixture
sent its request before the native daemon's initial unsolicited announcement.
Previously GetHostAddresses had accidentally supplied a warm-up delay. The test
now waits for an actual A announcement with a four-second deadline before testing
the separate legacy direct response. All 16 native discovery tests then passed.
This does not add a sleep, query loop or second responder to production code.

Debug was rebuilt and reopened as PID 78268. Its listener remains only at
192.168.1.152:48729; a PC hostname HTTP request returned 200 in 1,222 ms. This is
PC-side verification, not a phone latency measurement. RC4.5 installed/release
hashes still match the frozen checkpoint. Both app builds have zero warnings and
errors; Core has 65 passing tests in each configuration; diff whitespace passes.

Final validation: full Release platform/application suite 1,008 passed with the
selected-LAN smokes enabled, plus 65 Core (1,073 total). Debug had 1,007 platform
cases pass in the full run and its corrected native fixture subsequently passed
with all 16 native cases; with Core, 1,073 distinct Debug cases have passed. No
browser assets changed; the earlier 491 browser assertions were not rerun for this
native-only correction.
