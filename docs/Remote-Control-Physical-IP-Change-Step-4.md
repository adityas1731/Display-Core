# Remote Control — physical IP-change acceptance

2026-10-11. Controlled same-adapter DHCP/IP-change acceptance passed the checks below, but Step 4 is NOT fully complete: the user's later specific reply reports that Safari did not reconnect after the DisplayCore restart. That correction supersedes the earlier broad confirmation. Original network configuration has been restored and verified; phone restart recovery remains unresolved.

## Windows baseline

- Selected adapter: Wi-Fi, RZ616 Wi-Fi 6E 160MHz, interface index 5.
- Selected interface ID: `{18E84213-0AAE-4DCC-A347-4EF886AAEB82}`.
- Network category: Private.
- IPv4: `192.168.1.160/24`, gateway `192.168.1.1`.
- DHCP: Disabled; IPv4 prefix/suffix origin: Manual.
- DNS: statically configured `192.168.1.1`.
- Stable hostname: `displaycore-d5834c4f.local`.
- Port: `48729` (existing configured port, not the ticket's example).
- Windows hostname resolution: `192.168.1.160`; no new address observed.
- Kestrel TCP listener: only `192.168.1.160:48729`, owning DisplayCore PID `77088`.
- Executable: usual workspace Debug `DisplayCore.exe`.
- Persistent Remote Server ID: `d5834c4f-c31e-4575-841c-3451551dcd42`.
- Active device identities: iPhone `117a0489-b9ed-41da-9138-c9f1b7312609`; lap `6d7f4437-903c-4089-a487-962921946000`.

Only non-secret settings/device fields were inspected. No cookies, credentials, pairing codes or CSRF values were collected. Windows DNS resolution is not by itself proof of post-transition iOS mDNS behavior.

## Physical baseline

The preceding two-client check instructed the user to use the .local address in iPhone Safari and a desktop browser, apply existing profiles alternately, and check connectivity, Current state, loading completion, monitor changes and absence of re-pair prompts. The user reported "all works". This supports the starting physical baseline; no exact physical timings were captured.

## Controlled transition

The user explicitly authorized temporarily switching only Wi-Fi IPv4 to automatic DHCP, keeping DNS unchanged and restoring the original fixed-IP configuration afterward. The guarded administrator helper verifies the exact adapter GUID, fixed address/prefix, gateway and DNS before modifying only IPv4 ActiveStore settings. A five-minute deadline restores the original fixed address even if the acceptance session is interrupted. Router, firewall and persistent network configuration are not modified.

First attempt (13:12:50 local time) obtained `192.168.1.153`, but its immediate sample caught Windows network identification reporting Public. The helper aborted and restored `192.168.1.160` with Private category, DHCP Disabled and unchanged DNS. This aborted attempt is not counted as acceptance. A bounded retry allows up to ten seconds for network identification, never treats Public as ready, and aborts immediately if a listener overlaps an active Public Wi-Fi address. It does not change network category or permit Public binding.

The retry began at approximately 13:15:04. By 13:15:12, Wi-Fi was Private with DHCP address `192.168.1.153/24`; Kestrel listened only on `192.168.1.153:48729`, still owned by PID `77088`. The selected address persisted as `.153`. Hostname, Server ID, both device IDs, credential hashes and revocation flags remained identical to baseline. Credential comparison was in-memory; no credential values were emitted into the report.

At 13:15:57, Windows resolved `displaycore-d5834c4f.local` to `.153`. Public-info requests through the hostname and new numeric endpoint returned HTTP 200. The old `.160` endpoint timed out; no old, wildcard, virtual or IPv6 HTTP listener was present on port 48729.

Do not assign an arbitrary unverified LAN address. Preserve the existing paired Safari .local session and device identities; do not scan another QR, re-pair, revoke, or clear site data for this test.

## Physical Safari observations

The user was asked whether the existing paired .local Safari tab recovered automatically without Refresh connection, new QR or re-pairing; whether two existing profile Applies changed the actual monitors and Current profile correctly; and whether Safari reload plus brief background/foreground use worked. The user replied "yass queen". These checks are PASS by user report, not an independently captured phone trace or precise timing measurement. The original two active device identities and credentials remained unchanged in sampled persisted state; no new device record appeared.

## Normal app shutdown/restart

The user reported a normal tray Exit. At 13:17:19 Windows confirmed no DisplayCore process and no TCP 48729 listener, while Wi-Fi remained Private on DHCP `.153`. This establishes shutdown unavailability; TTL-zero withdrawal packets were not independently captured (production diagnostic file logging is disabled).

The same usual Debug executable was restarted. PID `80656` was listening only on `.153:48729` by 13:17:54, and Windows .local resolution again returned `.153`. Identity and device records remained unchanged. The earlier broad "all works" reply was initially interpreted as restart success. The user's later reply to the exact restart question was "safari did not connect lad". Physical Safari restart recovery is therefore NOT passed; its cause has not been established. Do not clear Safari data or re-pair to hide this failure.

At approximately 14:50, a fresh read-only check found no DisplayCore process or TCP listener on 48729, while Windows resolved the stable hostname to `.160`. Numeric HTTP was refused and hostname HTTP timed out. This explains unavailability at that later moment (the app was fully closed), but does not establish the cause of the earlier failed phone restart check.

## Post-transition request validation

After restart on `.153`, non-mutating probes returned:

| Probe | Observed result |
|---|---|
| Correct stable Host, public info | HTTP 200 |
| Unexpected Host | HTTP 403 `network_denied` |
| Correct stable Origin, deliberately nonexistent POST route | HTTP 404 `not_found` (Origin gate accepted, no mutation dispatched) |
| Unexpected Origin | HTTP 403 `origin_denied` |
| Numeric diagnostic Origin submitted to stable Host | HTTP 403 `origin_denied` |
| State request without credentials | HTTP 401 `authentication_required` |

An earlier batch happened after the user's Exit and got connection refusals; only the rerun above is used as validation evidence. No cookies or CSRF tokens were used by these probes. CSRF and Touch Echo implementation are unchanged; their previously passing automated tests were not rerun for this physical-only test. Fresh-device Touch Echo was not physically repeated, and the primary iPhone was never re-paired.

## Wi-Fi recovery confirmation

The user was explicitly asked whether "all works" included turning the laptop's Wi-Fi off and back on, with Safari reconnecting without re-pairing. The user replied "yesssiiirrr]". Wi-Fi recovery is PASS by user report. The off interval was not independently sampled: at 13:19:15 Wi-Fi was still Up, and the final explicit confirmation arrived after the helper restored `.160`. Therefore this ancillary Wi-Fi check is not represented as a captured `.153` disconnect/reconnect trace. The earlier uncontrolled .153-to-.160 observation is not the evidence used for the controlled IP-change pass.

At 13:23:58, final read-only checks again confirmed Private Wi-Fi, fixed `.160/24`, DHCP Disabled, unchanged DNS `.1`, the same hostname/Server ID/two device IDs, and only PID `80656` listening on `.160:48729`. Windows hostname resolution returned `.160`.

## Restoration

The retry's five-minute deadline automatically restored the original fixed IPv4 at 13:20:04. By 13:20:12, the helper verified `.160/24`, DHCP Disabled, gateway `.1` with original metric 0, unchanged DNS `.1`, Private category and listener only on `.160:48729`. Server ID, hostname, device records, credentials and revocation remained unchanged; the retry report has no errors. At 13:20:47, independent checks confirmed the .local name resolved to `.160`, public info returned HTTP 200, only PID `80656` listened on `.160:48729`, and the helper had exited. Persistent network settings were never changed. The return transition was verified on Windows; physical Safari return-transition confirmation is not yet separately reported.

`git diff --check` passed; existing LF-to-CRLF notices only. Guarded helper PowerShell syntax parsing passed. No production changes were needed, so prior application/browser suite results were not rerun or represented as new results for this physical test.

Only guarded diagnostic tooling and this acceptance report were added/updated. No production implementation, UI, authentication, version, commit, push, package or tag changes were made.

## Subsequent restart recheck

At the later Step-5 investigation, the user reopened the usual Debug app and reported that the existing Safari tab reconnected without re-pairing. Read-only Windows checks found PID `86208` bound only to `192.168.1.160:48729`. This is a successful restart recheck on the restored address, not proof of the cause of the earlier failed `.153` restart. Both observations are retained; no Safari data or credentials were migrated or cleared.

## Final Step-4 report

| Requested result | Finding |
|---|---|
| OLD IPv4 | `192.168.1.160` |
| NEW DHCP IPv4 | `192.168.1.153` |
| Stable hostname | `displaycore-d5834c4f.local` |
| Hostname changed | No |
| Kestrel rebound | PASS — observed `.153:48729`, same PID `77088` before normal app restart |
| Old listener removed | PASS — only `.153:48729` present; old `.160` endpoint unreachable during changed-IP window |
| mDNS new resolution | `displaycore-d5834c4f.local` → `.153`; Windows resolution and HTTP verified, physical Safari recovery confirmed |
| iPhone automatic rediscovery | PASS by user report, without Refresh connection or changing the URL |
| Safari authentication survived | PASS by user report; no QR/PIN/Touch Echo or re-pair required |
| Re-pair required | No |
| New device record created | No — original two device IDs and credentials/revocation unchanged in helper samples |
| Profile Apply after change | PASS by user report — two existing profiles, real monitors and Current state |
| Safari reload/background recovery | PASS by user report |
| DisplayCore restart recovery | NOT PASSED — Windows shutdown and restarted `.153` listener observed, but the user's specific later reply reports Safari did not reconnect; cause unresolved |
| Wi-Fi reconnect recovery | PASS by user report; off interval not independently observed, confirmation after fixed-IP restoration |
| Security regression checks | PASS for inspected listener scope, Host/Origin rejection, unpaired access denial and stable identity/device records; CSRF/Touch Echo unchanged, previous automated coverage retained |
| Overall DHCP/IP-change resilience | PARTIAL — controlled selected-Private-LAN IPv4 transition passed; phone restart recovery remains unresolved |
| Original settings restored | PASS — `.160/24`, DHCP Disabled, gateway/DNS `.1`, Private network; helper exited |
| Defects | Reported phone restart recovery failure remains unresolved; no root cause established. First attempt safely aborted on transient Public identification; bounded retry succeeded without changing category/security policy |
| Production code changes | None |
| Diagnostic/report changes | `tools/Test-RemotePhysicalIpChange.ps1`; this report |
| New automated application tests/builds | Not run: no production implementation changes were required. Prior multi-client validation remains Debug 946, Release 946, combined browser assertions 249; these are prior results, not fresh Step-4 runs |
| Helper syntax | PASS |
| git diff --check | PASS; existing LF-to-CRLF notices only |
| Warnings/errors | No new compiler run; first safety-abort reason retained, successful retry report has zero errors. Initial request probes after app Exit failed as expected, then passed after restart |

Production diagnostic file logging was disabled; no app-level mDNS withdrawal/reannouncement log or TTL-zero packet capture was collected. The report instead preserves non-secret timed network/listener/identity observations and distinguishes physical user reports from independent Windows checks. No precise iPhone latency was measured. No claim is made about other routers, Public/VPN networks, hostile LAN security, or arbitrary adapter changes.

Stop after Step 4. No final security review, release preparation, commit, push, package, tag or version change was performed.
