# RC4.6: reproduced mDNS publisher shutdown and correction

## Proven failure, not another timer adjustment

The running Debug app could be made to lose all hostname responses while its numeric HTTP
listener remained healthy. A single 5,000-byte UDP datagram sent to this PC's own link-local
discovery socket reproduced the split. It was not a LAN broadcast or a phone request.

Before correction (`publisher-error-before.log`):

- Owned-name DNS query before the datagram: reply in 5 ms.
- Same query afterward, with a distinct transaction ID: no reply within 2,013 ms.
- Numeric `/api/v1/public/info` afterward: HTTP 200.

`Publication.ReceiveAsync` treated every socket exception as a publisher-wide failure and
cancelled every discovery worker. Windows reports an oversized UDP receive as `MessageSize`;
an ICMP rejection from a previously contacted peer can surface as `ConnectionReset` on a
subsequent receive or send. Neither necessarily means that the NIC or socket has disappeared.
The existing post-receive truncated-packet check could not handle an exception thrown before
the receive returned. Kestrel's independent lifetime explains why numeric HTTP survived.

Independent IPv4 and IPv6 socket controls reproduced these Windows error paths. This agrees
with Microsoft's [WSAMSG truncation documentation](https://learn.microsoft.com/en-us/windows/win32/api/ws2def/ns-ws2def-wsamsg)
and [WSASendTo peer-error documentation](https://learn.microsoft.com/en-us/windows/win32/api/winsock2/nf-winsock2-wsasendto).

This proves a concrete server bug capable of producing the reported symptom. It does **not**
prove which historical packet triggered the iPhone incident: no historical phone packet capture
exists. Physical Safari delay acceptance is therefore not claimed.

## Correction

- `RemoteMdnsIo.cs` discards only the three per-datagram/peer error categories: `MessageSize`,
  `ConnectionReset`, and `ConnectionRefused`. The receive loop continues on the same socket.
- A send encountering a previous peer rejection retries once, never indefinitely. An oversized
  send fails without retry. Failed sends do not emit successful-reply events or advance the
  multicast timestamp. Startup requires at least one successful probe/announcement transport.
- Cancellation, disposed sockets, NIC loss and other socket errors still propagate to the
  existing publication failure/recovery lifecycle. No firewall, network-selection or binding
  rules were relaxed.
- The 4,096-byte packet limit, framing checks, selected-interface checks, bounded reply queue,
  and ten-replies-per-second ceiling remain enforced. Partial oversized data is never parsed.
- Numeric-only Kestrel binding, hostname identity, credentials, pairing admission, mobile
  consent, desktop confirmation, CSRF, expiry, revocation and persistence are unchanged.

The separate [multipart-query correction](RC4.6-mDNS-Multipart-Query-Fix.md) is also included:
complete TC queries are deferred and answered with bounded known-answer suppression instead
of silently discarded. That regression fails with the original parser mask and passes on both
discovery transports with the corrected parser.

## Final running-build replay

Corrected Debug PID **168840** was launched from:

`C:\Project\Monitor\src\DisplayCore.App\bin\Debug\net8.0-windows10.0.19041.0\win-x64\DisplayCore.exe`

It owns the sole HTTP listener `192.168.1.152:48729`. The hostname remains
`displaycore-d5834c4f.local`. The app-output platform DLL and built platform DLL both hash to
`1C6FD4A58FAA74FD0902CB1CB53C03F66C580F4556F048B3354062D7820A7D0C` (SHA-256).

Three final same-PC replays (`udp-io-final-running-proof.log`):

| Replay | DNS before error | DNS after error | Numeric HTTP after error |
| --- | --- | --- | --- |
| 1 | 8 ms | 14 ms | 200 |
| 2 | 6 ms | 31 ms | 200 |
| 3 | 25 ms | 16 ms | 200 |

An earlier bounded EventPipe trace of the receive correction independently recorded three
discarded size errors followed by six successful queries/replies. It stores numeric event
metadata only; unknown error endpoints are explicitly marked unknown, not attributed to a phone.
All diagnostic traces and probe processes are stopped.

## Validation and frozen release

- Full Debug: **1,052 passed**, 65 Core + 987 Windows; zero failed/skipped.
- Focused discovery: **112 passed**, including twelve UDP I/O regressions and fifteen
  multipart-query cases. These are subsets, not additional full-suite totals.
- Explicit admission/consent/pending-pairing subset: **50 passed**.
- Browser: **491 assertions passed** (275 + 38 + 112 + 66), synthetic Chromium. Web sources
  did not change after that rerun; these results are not physical Safari acceptance.
- Final Debug and Release app builds: zero warnings/errors.
- Full Release: **1,052 passed**, 65 Core + 987 Windows; zero failed/skipped.
- Final `git diff --check`: PASS (exit 0); checkout LF-to-CRLF notices only.

The initial unrestricted-parallel solution validation attempt was interrupted after build-worker
startup stalled. Validation was rerun against both test projects with bounded build parallelism.
The restricted WinUI build also failed without compiler diagnostics; the normal user-context
WinUI build succeeded. Neither attempt is presented as a passing test run.

All six frozen RC4.5 release-file SHA-256 hashes match the pre-work baseline. The installed
RC4.5 executable remains `D46447868456C40B2199E640745984969708E98D657C6D4D91F8C076F9549FC0`.
The user-authorized installed process was closed, not modified; only Debug was rebuilt/reopened.
HEAD and peeled `v1.0.0-rc4.5` remain `cb5317adc35d1f0613041ca983643d8358dd9824`.
No commit, push, package, tag, version bump, pairing mutation, credential reset, router change,
certificate installation or phone reload request was performed for this correction.

Evidence is local under `artifacts/rc4.6-pairing-ui/`: `publisher-error-before.log`,
`publisher-error-after.log`, `udp-fixed-proof.nettrace`, `udp-fixed-proof.jsonl`,
`udp-io-final-running-proof.log`, `udp-io-final-discovery.log`, `udp-io-final-debug.log`,
`udp-io-final-release.log`, `udp-io-final-debug-build.log`, `udp-io-final-release-build.log`,
`hop-limit-browser.log`, and `tc-security-consent.log`.
