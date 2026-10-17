# DisplayCore 1.0.0-rc4.5

Release-candidate source freeze: 2026-10-17. This is not the stable 1.0.0 release.

## Version selection

The previous local release artifacts are 1.0.0-rc4.3 and 1.0.0-rc4.4, associated with commits 26180bb and 58ad009 respectively. On preparation, origin/main matches local main at 58ad009; published RC tags stop at v1.0.0-rc4.2.1 and GitHub has no release entries. Neither the v1.0.0-rc4.5 tag nor its artifact directory exists. RC4.5 is the next unused local RC increment; older tags and artifacts must not be replaced.

The repository keeps local builds identified as development. The existing release pipeline supplies the chosen semantic version to the published binaries and installer; no stable-version constant or feature/UI change is introduced for this freeze.

## Included work since RC4.4

- Private-physical-LAN-only, authenticated, profile-only Remote Control server and browser client.
- Device name and mandatory one-time PIN, mobile Slide to connect consent and independent desktop confirmation; expiry, cancellation, replay protection, revocation and host-only browser credentials.
- Step-5 pairing-admission remediation and preserved security regression coverage.
- Persistent server identity and stable `.local` hostname, selected-interface mDNS, numeric diagnostic fallback and same-adapter IP-change recovery.
- Multi-client current-profile synchronization and shared display mutation ownership across desktop, tray, hotkeys and remote operations.
- Theme/accent-aware desktop and mobile Remote Control presentation, with responsive light/dark layouts.
- Idle-discovery corrections: IPv6 mDNS transport without an IPv6 HTTP endpoint, bounded queued replies for simultaneous lookups, explicit negative DNS record responses and cold-cache reply routing.
- Conservative Step-6 cleanup, persistence compatibility, locked dependency graph and third-party notices.

Historical security and acceptance documents retain their original evidence and limitations. The original Step-5 finding report is pre-fix evidence, not the final implementation state. Live protocol names containing Touch Echo remain for compatibility; current user-facing flow is Slide to connect / mobile consent / desktop confirmation.

## Validation and acceptance policy

The expected source baseline is 981 passing tests per configuration (65 Core + 916 Platform/Application) and 313 browser assertions (275 phone page + 38 multi-client). Final commands must rerun these without bypassing security or transaction tests. The release pipeline independently restores locked dependencies, builds/tests Debug and Release, publishes self-contained win-x64, builds the installer, checks portable parity and package hygiene, scans with Defender where available, and generates SHA-256 checksums.

The user confirmed successful extended-idle Safari `.local` operation on the development build. This is historical physical acceptance, not evidence that the final installer was tested.

Installer acceptance must use the actual RC4.5 package and preserve existing profiles, configuration, server identity and paired-device credentials. Confirm installation/launch, tray/background behavior, displays/topology, display settings, profiles/wallpapers, safe Apply, selected-Private-LAN Remote Control, stable hostname, existing-phone reconnection, new-device consent/desktop confirmation, test-device revocation, Remote Off/full Exit, portable launch and safe uninstall behavior. Do not revoke or reset an existing trusted phone merely to test installation. Do not deliberately break the real monitor configuration to exercise rollback; retain automated transaction/rollback coverage.

Unsigned distribution must be disclosed unless a trusted signing identity is actually configured and verified. Windows security prompts and permission decisions remain user-controlled.

The first packaging attempt rejected the standard ASP.NET `Microsoft.Extensions.Configuration.UserSecrets.dll` by filename. The hygiene guard now permits only that exact root-level assembly when its assembly identity, Microsoft public-key token and valid Microsoft .NET Authenticode signature all match. Arbitrary secret/credential filenames, renamed files, tampered/unsigned lookalikes and nested copies remain rejected. `tools/Test-PackageHygiene.ps1` exercises the narrow exception. Failed staging artifacts are retained; no existing release output is overwritten.

Only after packaged-build acceptance may an annotated v1.0.0-rc4.5 tag be created and pushed to the exact packaged release commit. Before that gate passes, a pushed source commit and generated installer are not a published, accepted RC. Automated packaging reports distinguish file/build validation from the separate physical acceptance record.

## Reproduction

Use `tools/Release-DisplayCore.ps1 -Version 1.0.0-rc4.5` after the validated source commit. It refuses to overwrite an existing release directory. Expected installer, portable ZIP, checksums, automated validation and publish tree are under `artifacts/release/1.0.0-rc4.5/`. The automated report records the exact source commit and environment.

Keep diagnostic archives, `docs/performance/`, caches, backups and intermediate artifacts outside the RC source commit. No DHCP-change test or user-data reset is part of release preparation.
