# RC4.6 — reproduced multipart mDNS timeout

17 October 2026. Development only; RC4.5 frozen. This report supersedes the staged-only state in earlier notes.

## Proven fault, without claiming unobserved phone behavior

`RemoteMdnsPacket.TryRead` used a DNS header rejection mask of `0x7a0f`. This rejected the TC bit on
**complete, valid query packets**, not merely damaged UDP datagrams. mDNS uses that query bit to tell
a responder that further known-answer packets follow. The parser therefore silently discarded an
entire legitimate lookup form before the reply planner ran. Ordinary A/AAAA/HTTPS controls did not
exercise this path, which is why their earlier passing results did not cover it.

[RFC 6762 §7.2](https://www.rfc-editor.org/rfc/rfc6762.html#section-7.2) specifies deferred handling and
known-answer suppression for this form. It is not sufficient to clear a rejection flag and reply immediately.

Controlled before/after evidence used an independent UDP client on the selected private NIC, source
port 5353, a random synthetic hostname, an AAAA question, the TC bit, and a fresh known A record.

- Restoring **only the exact old rejection mask** made the wire regression fail: no usable answer
  arrived within its three-second receive deadline. The new mask was restored in `finally`.
- With the correction, the same lookup received its negative answer, with the cached A suppressed.
- Final real-wire results: IPv4 **452 ms**, IPv6 **510 ms** including response-queue scheduling.
  An earlier IPv4 run measured **408 ms**. These are PC wire-test measurements, not Safari timings.

This proves an application DNS timeout and its correction. It does **not** prove that the iPhone's
previous five-minute wait contained a TC query; no such physical packet was captured. Do not describe
this as completed physical Safari acceptance or fabricate that missing causal link.

## Implementation

- Accept correctly framed TC queries while retaining packet/name/count/RDATA bounds and rejecting
  invalid opcodes, incomplete packets and truncated responses as before.
- Accumulate at most 32 peer/transport-specific batches. Each retains one owned question and two
  knowledge bits, not peer RDATA. A single cancellation-aware worker sleeps when idle; no timer polling
  or task is created per packet. Continued TC traffic cannot extend a batch beyond two seconds.
- Wait a randomized 400–500 ms continuation window. Unrelated ordinary clients are not held behind it.
- Suppress only matching fresh A/NSEC records at the half-TTL threshold. Foreign addresses, names,
  classes, stale entries and malformed negative data do not suppress replies. Compressed/noncanonical
  NSEC RDATA is conservatively not used for suppression; it does not block the lookup.
- Preserve immediate probe defense, legacy question/ID behavior, source/interface restrictions,
  conflict handling, queue capacity, response-rate budget, withdrawal, stable hostname and DHCP lifecycle.
- Include the suppression mask in reply coalescing: a pending negative-only multicast must not discard
  another client's needed A-only answer.
- Add opt-in numeric datagram-stage observations before rejection, with a self-generated-source bit.
  No DNS names, addresses, packet bodies, URLs, cookies or pairing data are in these events.

There is no new HTTP endpoint, authority operation, persistent configuration/schema, dependency,
firewall change or UI redesign. The previous direct-reply hop-limit correction remains.

## Runtime application and frozen release

Debug PID 143928 was stopped after exact-path verification and the normal Debug project rebuilt.
Installed RC4.5 then started from Explorer and owned port 48729. The guard refused to launch a second
instance. The user explicitly authorized closing **only that running installed instance** (PID 96592)
and launching Debug; no Safari reload was requested.

Debug then reopened as PID **144580**, from:

`C:\Project\Monitor\src\DisplayCore.App\bin\Debug\net8.0-windows10.0.19041.0\win-x64\DisplayCore.exe`

It owns the sole HTTP listener at `192.168.1.152:48729`, with stable hostname
`displaycore-d5834c4f.local`. The app-output platform DLL matches the built platform DLL:
SHA-256 `CC8385B1875AF985AE00EBE83A2E6FCE573DD48DE2711D816B0BC05C1E693941`.
The installed RC4.5 executable was hashed immediately before and after the authorized process switch;
both were `D46447868456C40B2199E640745984969708E98D657C6D4D91F8C076F9549FC0`.

No production pairing, revoke, profile Apply, credential reset, hostname change, browser storage change,
commit, push, package, tag, version change or installed-binary replacement occurred.

## What the passive runtime trace actually established

A bounded two-minute EventPipe trace on the corrected Debug process recorded 45 numeric DNS events:
27 parsed self-generated datagrams, nine owned-name self queries and nine replies. Six multicast controls
(A/AAAA/HTTPS over IPv4/IPv6) succeeded in 6–109 ms. Direct link-local IPv6 controls succeeded; direct
IPv4 controls again timed out. All recorded datagram/query sources were self-generated. Kestrel recorded
zero connections in that window. The desktop observation also reported no device HTTP request yet.

There was **no remote phone query to classify as accepted, malformed or rejected**. This is not evidence
that Safari was actively attempting during the window, nor proof of an extender fault. The code fault
above is proven; attribution of the historical phone stall remains open.

Other safe checks were kept separate from conclusions:

- Existing Bonjour shares port 5353. A temporary NIC-restricted Bonjour record registration did not
  satisfy direct/negative controls, even after correcting the probe's hop limits. It was withdrawn;
  the proposed native-API replacement was **not integrated**.
- Four reverse-address DNS controls to the last-known phone address and one ping timed out. Neither
  proves a browsing failure or multicast isolation; phone state/address and response policy are unknown.
- No effective Private-profile firewall block applying to DisplayCore was found. The sandbox block
  rules target a different user SID from Debug's verified owner; they were not disabled or modified.
- Packet capture requiring administrator privileges was unavailable in this session. No capture driver,
  administrator bypass, firewall exception or system DNS change was introduced.

## Validation

- Full Debug: **1,040 passed**, 65 Core + 975 Windows, zero failed/skipped.
- Full Release: **1,040 passed**, 65 Core + 975 Windows, zero failed/skipped.
- Focused discovery: **100 passed**, including the selected-LAN opt-in IPv4/IPv6 wire and lifecycle cases.
- Explicit admission/consent/pending-pairing subset: **50 passed** (included in the full inventory).
- Browser rerun: **491 assertions passed** (275 + 38 + 112 + 66), synthetic Chromium, not physical Safari.
- Debug/Release builds: zero warnings/errors. The initial cancellation test asserted the wrong exact
  exception subtype; that test assertion was corrected, then the complete suites passed.
- `git diff --check`: checked separately; checkout LF-to-CRLF notices are not build warnings.

Fifteen new test cases cover framing, both window endpoints, cancellation without idle polling,
continuations, record-by-record suppression, unrelated clients/transports, memory/lifetime bounds,
partial-reply coalescing and both real wire transports. The explicit old-mask failure is deliberate
before-fix evidence, not a failure in the final suites.

Local evidence: `artifacts/rc4.6-pairing-ui/tc-before-wire.log`, `tc-final-discovery.log`,
`tc-final-debug.log`, `tc-final-release.log`, `tc-security-consent.log`,
`tc-applied-observation.nettrace`, `tc-applied-dns.jsonl`, `tc-applied-http.jsonl`.
The trace is stopped. No ongoing capture or automation was left running.

## Subsequent publisher-lifetime finding

The running-build and test totals above describe the multipart-query checkpoint, not the final
combined patch. A subsequent [UDP publisher-lifetime correction](RC4.6-mDNS-UDP-Lifecycle-Fix.md)
reproduced discovery shutdown while numeric HTTP survived, corrected the Windows datagram-error
handling, and supersedes the runtime/build validation totals above. Physical Safari attribution
remains explicitly unclaimed.
