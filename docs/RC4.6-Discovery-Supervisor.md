# RC4.6 discovery lifecycle supervisor

Implemented and locally verified 2026-10-20. RC4.5 remains frozen. No version,
package, installer, service, firewall, adapter, router, or phone changes.

## Behavior

- Subscribe to selected-interface and unicast-address changes and system resume.
  Native callbacks only invalidate a generation; a 500 ms quiet period coalesces
  bursts. The existing five-second controller loop consumes that generation.
- Revalidate the selected Private physical LAN before acting. A changed generation
  with the same eligible IPv4 rebuilds discovery only, under the controller gate;
  it does not restart HTTP or replace the saved hostname, identity, or credentials.
  An ineligible network still closes HTTP through the existing fail-closed path.
- Retire and await the old discovery backend before choosing the next backend:
  Bonjour registration if available, otherwise managed publication. There is no
  second simultaneous backend and no new service polling or installation.
- Successful managed probing/publication no longer depends on a cached Windows
  hostname lookup. A stale resolver entry must not withdraw the fresh record that
  is needed to replace it.
- After a 30-second grace period, observe a fresh direct A query from an ephemeral
  selected-address UDP socket, with a random nonzero ID and a 750 ms deadline.
  Accept only the selected source address/5353, matching ID/name/class, positive
  TTL, and current A address. Unsolicited multicast announcements and cached OS
  resolver results cannot satisfy this observation.
- Three consecutive timeouts (five seconds apart after the first) permit one
  discovery-only rebuild per network generation. A successful response or unknown
  observation clears the consecutive-miss count, but does not replenish an
  already-used recovery budget. Exhausted observations return to 30-second cadence.
  A failed health-triggered rebuild waits for a new generation or explicit retry,
  rather than entering an endless withdrawal/republication loop.
- Read-only UDP ownership metadata makes a timeout with another process's
  exact-address socket an `OtherResponderPresent` observation. It does not trigger
  recovery or imply proven packet interception. Broker registrations are handled
  separately because a broker normally has another PID.
- Health observer exceptions do not stop HTTP. Repeated initialization does not
  create duplicate watchers. Withdrawal/disposal unregisters native callbacks.

Only the existing real conflict path may advance a hostname. A timeout is never
treated as a conflict. There is no new pairing flow or trust migration. The
existing UI behavior when discovery is unavailable, including its numeric
fallback display, is unchanged; preserving stored identity is not a claim that
the unavailable hostname has become reachable.

## Verification

- Windows platform suite: **1,028 passed Debug; 1,028 passed Release**.
- Core suite: **65 passed Debug; 65 passed Release**.
- App builds: **Debug and Release both zero warnings/errors**.
- Six additional managed IPv4/IPv6 wire cases explicitly enabled with
  `DISPLAYCORE_MDNS_IDLE_SMOKE=1` passed: withdrawal/restart, cold concurrent
  queries, and truncated-query known-answer handling. The filter excluded
  installed-Bonjour-only cases.
- Full platform runs explicitly enabled
  `DISPLAYCORE_MDNS_COEXISTENCE_SMOKE=1` and
  `DISPLAYCORE_MDNS_NO_BONJOUR_SMOKE=1`. The real-absence test used actual Bonjour
  detection, repeated three managed starts/withdrawals, checked fresh health
  responses and direct A/AAAA/HTTPS answers, and checked watcher removal.
- Twelve supervisor cases cover generation coalescing, same-address rebuild
  without HTTP restart or credential loss, revocation preservation, Private
  network revalidation, an event during publication, bounded consecutive misses,
  unknown/shared-owner observations, failed-recovery suppression, observer
  exceptions, native registration/disposal, and callback filtering.
- Successful native subscription and direct callback-handler tests are not a
  physical sleep/resume test. No suspend, network toggle, or phone test was run.
- Optional installed-Bonjour integration tests were not enabled: Bonjour is
  absent. The framework counts early-return opt-in cases as passed; suite totals
  must not be read as installed-Bonjour or physical-device coverage.
- `git diff --check` passed. Existing unrelated working-tree changes were retained.
- The path-verified workspace Debug process was stopped for builds/tests and
  reopened as PID51564. Its HTTP listener remained selected-IPv4-only at
  `192.168.1.152:48729`; managed UDP5353 sockets were present. Read-only comparison
  with the preceding settings backup confirmed the same saved hostname,
  server identity, and one unchanged device record. This is local startup
  verification, not phone acceptance.
- All six frozen RC4.5 release-file SHA256 values match the recorded baseline.
  Installed `C:\Program Files\DisplayCore\DisplayCore.exe` remains
  `D46447868456C40B2199E640745984969708E98D657C6D4D91F8C076F9549FC0`.

## Limits and API verification

The supervisor repairs a concrete lifecycle gap: brief network/resume transitions
can invalidate sockets while the selected address remains unchanged. Reboot
success is consistent with that gap, not proof that it caused the earlier phone
failure or that an uninstalled Bonjour service was responsible.

Fresh local wire health is diagnostic evidence, not an end-to-end Safari check.
An earlier shared exact-address socket can still receive direct unicast queries
exclusively; restarting this application cannot force that other process to
answer for DisplayCore. The coexistence test deliberately characterizes this
unresolved case while checking that multicast still works. It is not universal
coexistence acceptance. This implementation does not change NSEC encoding or the
existing periodic announcement policy.

Microsoft explicitly documents `DEVICE_NOTIFY_CALLBACK` for the implemented
User32 `RegisterSuspendResumeNotification` API, with a
`DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS` pointer and matching unregister operation.
The Powrprof API is another supported callback interface, not a required fix to
this documented User32 usage.

Sources:

- [RegisterSuspendResumeNotification](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-registersuspendresumenotification)
- [PowerRegisterSuspendResumeNotification](https://learn.microsoft.com/en-us/windows/win32/api/powerbase/nf-powerbase-powerregistersuspendresumenotification)
- [NotifyIpInterfaceChange](https://learn.microsoft.com/en-us/windows/win32/api/netioapi/nf-netioapi-notifyipinterfacechange)
- [NotifyUnicastIpAddressChange](https://learn.microsoft.com/en-us/windows/win32/api/netioapi/nf-netioapi-notifyunicastipaddresschange)
- [RFC6762 multiple responders](https://www.rfc-editor.org/rfc/rfc6762.html#section-15)
- [Windows shared socket semantics](https://learn.microsoft.com/en-us/windows/win32/winsock/using-so-reuseaddr-and-so-exclusiveaddruse)
