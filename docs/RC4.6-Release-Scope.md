# RC4.6 reliability freeze

21 October 2026. Baseline cb5317adc35d1f0613041ca983643d8358dd9824
(frozen v1.0.0-rc4.5). Local and remote v1.0.0-rc4.6 and release destination
were unused at preparation time.

Included: discovery parsing/reply/lifetime fixes, single Bonjour-or-managed
backend, selected-interface/address/resume notification, discovery supervisor,
correlated fresh health observations, bounded recovery, hostname/credential
preservation, listener recovery, HTTP idle/framing and embedded-page startup
recovery. Supporting tests and historical technical evidence retained.

Excluded: all desktop pairing metadata/layout/style changes, mobile pairing
presentation redesign, additional public desktop QR controls, browser metadata
model and its tests, design work, diagnostic ZIP, performance documents and
experimental firewall scripts. The original working tree is preserved. This
isolated checkout retains RC4.5 presentation with reliability-only bootstrap
changes. No new dependencies, schema, credential migration or authentication
authority changes. Historical reports describe larger development snapshots;
their totals and presentation descriptions are not this release manifest.

Fresh isolated-source validation:
- Debug: 1,007 Windows + 65 Core = 1,072 passed, zero failures/skips.
- Release: 1,007 Windows + 65 Core = 1,072 passed, zero failures/skips.
- Both full runs enabled COEXISTENCE_SMOKE and NO_BONJOUR_SMOKE.
- Additional managed idle/withdrawal/cold/TC filtered run: 14 passed, including
  six opted-in IPv4/IPv6 wire cases. Counts overlap full-suite cases.
- Browser: 275 mobile/security + 38 multi-client + 66 startup recovery = 379
  assertions passed in synthetic Chromium. Removed redesign-only suite excluded.
- Locked dependency restore passed. Dependency manifests/locks unchanged.
- User reported successful physical .local operation across multiple days;
  this is user-provided development acceptance, not packaged acceptance.
- Installed Bonjour absent; native-Bonjour opt-in cases not enabled. Framework
  totals include opt-in early-return cases; totals do not imply those ran on wire.
- Exact-address shared-port interception remains documented; diagnostic passing
  cases do not establish universal coexistence with every responder.

The existing release pipeline produces the final build/package/checksum report.
Unsigned distribution remains explicit. Installer execution, profile/display
operation and packaged Safari acceptance must be reported separately from ZIP
parity, process launch, test fixtures and earlier user acceptance. Existing RC4.5
installation must not be overwritten for acceptance.
