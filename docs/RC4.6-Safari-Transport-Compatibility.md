# RC4.6 Safari HTTP/1 transport compatibility

2026-10-17. Development candidate only; RC4.5 remains frozen.

## Physical report and observations

After reopening the recovery/bootstrap Debug build, the user reported that the existing Safari tab still
stalled during navigation. This is evidence that the initial loading issue was not resolved by the earlier
JavaScript recovery fix. Do not describe those changes as a confirmed navigation-delay fix.

A short Kestrel connection/request metadata trace was taken from Debug process 116512, then detached.
PC controls returned HTTP 200: numeric root approximately 37 ms; hostname root approximately 180 ms.
The first capture observed only the PC control requests. This alone does not diagnose a network fault or
prove exact overlap with every phone attempt.

A second 45-second capture, during the requested numeric-address control window, observed the phone
connecting and requesting `/`, both scripts, public info, session check and profile state. The two page
handlers completed in approximately 1.27 ms and 0.15 ms; scripts in 0.11–0.25 ms; session checks in
0.25–26.83 ms; profile-state reads in 18–40 ms. Repeated state polling establishes that JavaScript ran
during that window. It is not a measured first-render time, response-delivery acknowledgement or proof
that the user's earlier delay disappeared. Host headers were not captured, so the trace alone does not
identify which browser origin produced each request.

Private-LAN firewall allow rules covered the actual Debug executable. The listener remained numeric-only
on the selected Private physical Wi-Fi IPv4. No firewall, adapter, DNS, router, credential or pairing changes
were made. These observations do not rule out every network or browser cause.

Local ignored artifacts: `artifacts/rc4.6-pairing-ui/navigation-stall.{nettrace,jsonl}` and
`numeric-navigation.{nettrace,jsonl}`. The selected Kestrel provider records connection/request metadata,
not HTTP headers, bodies, cookies or codes; the decoder emits only allowlisted paths or `other`.

## Single-variable compatibility change

Apple's Frameworks Engineer recommends keeping HTTP/1 idle connections available beyond Safari's
approximately 29-second idle-reuse window. This supports a targeted compatibility experiment, not a claim
that all initial-navigation failures have this cause.

Source: [Apple Developer Forums — Safari HTTP/1 connection reuse](https://developer.apple.com/forums/thread/796906).

Change in `RemoteServer.StartAsync`: `KeepAliveTimeout` **15 seconds → 60 seconds**.
All other transport/protocol/security settings are unchanged:

- HTTP/1 on the selected validated Private physical IPv4 only; no wildcard or IPv6 HTTP binding.
- Five-second request-header timeout, 32 concurrent connections, 8,192 header bytes and 4,096 body bytes.
- Exact Host/Origin validation, CSRF, rate limits, authentication, desktop-started pairing, mobile consent,
  desktop confirmation, one-time claim, expiry/cancel/replay protection and revocation.
- No forced connection-close header, HTTP/2/TLS migration, mutation retries or cookie migration.
- Stable hostname, mDNS, numeric fallback and persisted settings remain unchanged.

The timeout applies to an idle reusable connection, not the initial DNS/TCP establishment deadline.
It cannot make an unreachable server reachable or execute page code before HTML arrives.

## Reproduction and regression checks

Added three actual-Kestrel tests in `RemoteConnectionTests.cs`, using temporary selected-Private-LAN
listeners and synthetic in-memory authority/profile fixtures, without announcing mDNS or touching real data:

1. Send and fully consume an explicitly framed page on a raw TCP socket, wait 31 seconds, then send another
   page request on **the same socket**. No HttpClient/browser automatic reconnect can hide closure.
   Before: fails under the original 15-second setting (31-second test; connection closed/reset).
   After: passes under 60 seconds. This reproduces the server idle-policy incompatibility, not Safari itself.
2. An incomplete HTTP header is rejected/closed within the separate short header budget, not held for
   the longer idle period.
3. Occupy 32 connections with completed page requests, verify the 33rd is rejected, close one and verify a
   replacement is served. No profile reads, Applies or device issuance occur.

Focused result: **3 passed, 0 failed/skipped**, approximately 38 seconds.
Logs: `idle-before.log` (intentional red baseline) and `transport-after.log` (green candidate).
The original red baseline is expected evidence, not a failure of the final build.
Full rebuilt Debug and Release suites: **1,014 passed each** (65 Core + 949 Windows), no failures or skips;
both builds have zero warnings/errors. The focused security/consent/pairing rerun passes 64 cases.

## Acceptance boundary

Physical follow-up: the user reports that `http://192.168.1.152:48729/` works perfectly, while
`http://displaycore-d5834c4f.local:48729/` still does not. This narrows the current failing attempt to the
hostname path; the idle compatibility change is **not** a solution for the remaining `.local` failure.
Do not count the numeric success as stable-hostname acceptance. The user has requested a simpler, faster
alternative. A direct-IP primary QR/address is being proposed, with its DHCP/origin limitation explicit;
it has not been silently implemented or used to migrate an existing paired browser.

The rebuilt candidate needs the user's existing paired Safari tab tested again, including warm reload,
background/return and extended idle. No new pairing or browser-data reset should be needed on the same
stable origin. The physical latency verdict is still pending; do not publish RC4.6 as delay-fixed without it.
If the initial stall remains, retain this as a tested compatibility change and continue at the earliest
unobserved stage rather than claiming a server-handler or pairing fix addresses a pre-request wait.

Current combined validation and executable path are tracked in
[RC4.6-Connection-Redesign-Implementation.md](RC4.6-Connection-Redesign-Implementation.md).
