# Built-in responder validation without Bonjour

18 October 2026. No production code was changed for this validation.

## Independent backend checks

The stale-resolver regression now runs against both backends. With native API
availability explicitly absent, the built-in backend kept its publication and
emitted the current IPv4 cache-flush announcement. Both backend cases passed.
This comparison uses installed Bonjour only to seed an old synthetic cached
record, so it is not represented as the service-off test below.

A separate controller regression repeatedly changes a synthetic adapter address
from A to B and back, with network loss between changes. It checks stable hostname
and server identity, correct selected-address publication, one unchanged paired
device, cookie continuity and continued denial of a revoked credential. This is
simulated DHCP/lifecycle coverage, not a physical Windows address change.

## Real Bonjour absence

Under the previously authorized bounded service stop/restore, the exact Debug
application was stopped and the existing Bonjour Service was temporarily stopped.
The helper runs only focused prebuilt tests and restores the original service
status/start type in finally. It changes no adapter, DNS, firewall, router,
production credential or installed release file.

The focused cases cover:

- Default production API detection selecting the built-in backend with no injected
  absence; native registration remains null, managed publication is non-null.
- Direct A, AAAA and HTTPS queries answered on the selected Private LAN, with the
  correct IPv4 and explicit negative records; three stop/start cycles under the
  same hostname.
- IPv4 and IPv6 known-answer/TC handling, cold IPv6 lookup, concurrent IPv4 clients,
  actual withdrawal packets and restart.
- The isolated address-round-trip/cookie/revocation regression described above.

Debug and Release: all eight focused cases passed in each configuration with
Bonjour actually stopped. The helper reports ExitCode 0 for both, Error null and
Restored true. Bonjour is verified Running / Automatic afterward. The original
Debug app was reopened. Installed RC4.5 and all six release hashes remain intact;
HEAD remains cb5317adc35d1f0613041ca983643d8358dd9824 and diff whitespace passes.
Reports: artifacts/rc4.6-pairing-ui/built-in-no-bonjour-result.json and
built-in-no-bonjour-{Debug,Release}.log.

An independent native API probe while the service was stopped returned
kDNSServiceErr_ServiceNotRunning (-65563) after 2,036 ms. Thus installed-but-stopped
Bonjour adds availability-check latency; this test does not claim identical
startup timing to either native operation or a machine without the DLL installed.

## Limits

These are actual selected-interface packet tests with Bonjour stopped, plus
simulated DHCP/session tests. No physical adapter address was changed and Safari
was not tested while the service was stopped. Therefore absence of a Bonjour
dependency is supported, but equal iPhone performance and a physical built-in-only
DHCP round trip are not yet accepted. The earlier user-confirmed phone tests used
the native backend. No additional phone action was requested for this validation.
