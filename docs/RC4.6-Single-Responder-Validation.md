# RC4.6 single discovery responder

18 October 2026.

Follow-up: a stale OS resolver result could withdraw a successfully admitted
native registration after an address change. Reproduction and correction are
documented in `RC4.6-DHCP-Return-Cache-Race.md`; the native success path no longer
uses cached local resolution to decide whether the announcement may remain live.

Subsequent phone observation: the user reports the existing `.local` URL opens
promptly. The QR still selected the numeric address, so the follow-up now selects
the advertised stable hostname for the primary QR/Open/Copy address and shows the
numeric listener as the LAN fallback. When discovery is unavailable the numeric
address remains usable. No automatic migration of numeric-IP cookies is attempted;
one hostname-origin enrollment is needed for phones paired only at an IP.
DHCP acceptance must then use that same hostname tab and saved hostname cookie.

`WindowsRemoteDiscovery` now selects one backend for each publication. Successful
Bonjour registration and local resolution return without creating the managed
publication or any DisplayCore UDP discovery sockets. Missing/not-running Bonjour
uses the managed implementation. Registration, conflict, timeout or resolution
failure is reported to the controller and cleaned up, rather than starting a
competing responder. Existing withdrawal/reconciliation handles subsequent retries.

The custom hostname, validated numeric HTTP bind, numeric primary URL, cookies,
pairing authority and persisted configuration are unchanged. No firewall, service,
router, version, package or RC4.5 change was made.

## Validation

- Debug: 1,005 platform/application tests plus the two subsequently added native
  failure cases passed; 65 Core tests passed (1,072 distinct passing cases).
- Release: 1,007 platform/application and 65 Core tests passed (1,072 total).
- Selected-LAN wire tests enabled in both configurations. Synthetic names only.
- Native integration verifies exactly one active backend, direct IPv4 A response,
  separately requested HTTPS negative response, record removal, cleared backend
  references and restart with the same hostname.
- Injected native conflict/error tests verify cleanup and no managed fallback.
- Managed-specific IPv4/IPv6, TC/known-answer and exact goodbye-layout tests now
  explicitly simulate absent Bonjour through an internal registration factory.
  Their packet contracts remain unchanged. The first automatic-backend full run
  failed five such tests because the native daemon does not produce the managed
  implementation's exact layouts/destinations. These are separate backend tests,
  not evidence that native IPv6 or TC interoperability is physically accepted.
- Existing credential/DHCP reannouncement, security and consent regressions pass.
- 491 browser assertions passed, using isolated Chromium fixtures.
- Final Debug/Release builds: zero warnings/errors. The first Debug build was
  locked by the old Debug process; that path-verified process was stopped and the
  build rerun successfully.
- `git diff --check` passed. Installed RC4.5 and all six frozen release file hashes
  match the earlier checkpoint.

## Running build

Debug PID 78752 owns only the HTTP listener at `192.168.1.152:48729`. The UDP endpoint
inventory contains no discovery socket for this PID; Bonjour PID 6328 owns the
selected-address DNS socket. Other unrelated applications' responders were not
altered. A PC request to the existing hostname returned HTTP 200 in 293 ms.

This demonstrates single-backend deployment and PC-side hostname access. It does
not establish Safari cold/idle latency or physical DHCP acceptance. No phone
reload, new pairing, credential transfer or physical address change was requested.
Existing numeric-IP cookies still do not automatically migrate to the hostname.
