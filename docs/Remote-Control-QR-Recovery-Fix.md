# Remote Control — same-tab QR pairing recovery

Historical token-QR recovery record, not the current pairing contract. Current QR contains no secret; every new device supplies a name and PC code, mobile consent and desktop confirmation. See [Step 6 cleanup](Repository-Cleanup-Step-6.md).

Implemented and checked on 2026-10-11. Physical Safari acceptance of this fix remains pending.

## Evidence and cause

The reported iPhone page reached DisplayCore over its `.local` address and received a server rate-limit response. The user confirmed that the desktop pairing dialog was still open and its countdown was above zero on the first failed attempt. This is not evidence of hostname-resolution failure or simple pairing expiry.

The browser previously read the QR bootstrap fragment only at initial page load. Opening a fresh QR in an existing `/pair` tab can change only the fragment, without reloading the document. A regression test reproduced submission of the previous bootstrap token instead of the newly scanned token. This is a demonstrated defect consistent with the report; the exact first physical failure was not captured in diagnostic logs.

QR mode intentionally hides the code field because the QR already supplies the one-time bootstrap. A rejected QR previously left that stale bootstrap selected, with no visible code fallback. Reloading discarded the bootstrap, but blank-code submissions could still consume attempts.

## Narrow changes

- Read fresh QR fragments on same-tab navigation and immediately scrub them from the visible URL.
- Keep the bootstrap in memory only; do not persist it or migrate credentials between origins.
- Add a subtle “Use a pairing code instead” option. A rejected QR reveals the code field and retains the device name.
- Reject missing/invalid device names or incomplete six-digit codes locally, without consuming a server attempt.
- Use short pairing-specific failure text. Respect the server's `Retry-After` by temporarily disabling Pair, with no added countdown and no automatic submission.
- Protect a newly scanned QR from being cleared by an older in-flight rejection.

Pairing TTL, attempt limits, device credentials, revocation, Server ID, Host/Origin/CSRF checks, discovery and network binding are unchanged. No production devices were paired, revoked or edited by automated testing.

## Verification

- Browser regression: 119 assertions pass, including same-tab QR replacement, invalid QR recovery, explicit code fallback, no blank-code POST, cooldown suppression, accent sync and reconnect behavior.
- Opt-in live selected-LAN test: passes with a temporary in-memory installation, actual mDNS hostname, actual Kestrel endpoint and Chromium. Same-tab QR pairing succeeds, a host-only HttpOnly SameSite=Strict cookie is accepted, profiles load, and reload preserves authentication. No profile Apply is performed.
- Full Debug suite: 894 tests pass (65 Core + 829 Platform/Application).
- Full Release suite: 894 tests pass (65 Core + 829 Platform/Application).
- Debug and Release app rebuilds: successful, zero warnings/errors. Whitespace checks also pass.

Chromium automation is not physical iPhone/Safari acceptance. Open the rebuilt app, wait out any existing one-minute cooldown, start a fresh desktop pairing session and scan its fresh QR while the countdown is running. Confirm profiles appear. Do not send QR images, tokens, codes or cookies.

No commit, push, tag, package, release/version change, DHCP manipulation or firewall change was performed.
