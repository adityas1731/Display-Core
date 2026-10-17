# Step 6 — repository-wide behavior-preserving cleanup

Completed 11 October 2026. Scope follows the user's full repository-wide specification supplied in chat, including the expanded clarification. No separate local specification was invented.

## Outcome and comparison basis

Three obsolete production files removed; one mixed test file renamed and its live coverage retained. Dead presentation helpers, disconnected shortcut handlers, unused native import, seven custom XAML styles, two brush keys and one CSS selector removed. QRCoder ownership moved to the desktop consumer. No current HTTP route, protocol identifier, persisted field, version or application feature was removed.

Before means the actual dirty working tree at the start of Step 6, not HEAD and not the original pre-fix security snapshot. Existing unrelated work, diagnostic ZIP, performance records, icon sources, prior artifacts and development caches were preserved.

| Metric | Before Step 6 | After Step 6 |
|---|---:|---:|
| Production C# files | 130 | 127 |
| Solution projects | 7 | 7 |
| Embedded browser assets | 4 | 4 |
| Source/test/tool physical text lines, including project/lock files | 38,695 | 38,209 |
| Net source/test/tool reduction | — | 486 lines |
| Inventoried repository text files | 238 | 236, including this report |
| Inventoried repository text lines | 40,777 | 40,471 |
| Net text reduction including this new report | — | 306 |
| Complete Debug tests | 960 | 959 |
| Complete Release tests | 960 | 959 |
| Browser assertions | 249 | 251 |

Line counts include blank lines, use Get-Content physical-line counts, and exclude ignored outputs, binaries and this report from the source/test/tool reduction. Minified CSS loses bytes but not physical lines. The complete inventory includes the selected text extensions (.cs, .csproj, .sln, .props, .targets, .json, .xaml, .js, .cjs, .css, .html, .ps1, .md, .txt, .yml, .yaml); packaging .iss, icon-generation .py, .cmd, manifest, assets and ignored folders were inspected separately and remain unchanged. This report contributes 174 lines; existing README/historical-document annotations add six lines. No formatting-only rewrite.

## Step 5 evidence handling

The sealed original report for scan 819f79aa-3118-4d20-9686-4c4023b54333 remains pre-fix evidence:
`C:/Users/Aditya/.codex/state/plugins/codex-security/scans/Monitor/58ad00974fa1f94bee1d6de5f26a0e0ecaf3628f_20261011T081526Z_trfxamnu/report.md`.

The post-fix state is the companion implementation/validation report:
`C:/Users/Aditya/.codex/state/plugins/codex-security/scans/Monitor/artifacts-360acf4001e34bf027ce38df6f40f9daae73532631d016e366cf361fd98098ff/artifacts/fix_report.md`, together with its `step5-validation.json`.

Neither canonical report was rewritten. Step 6 starts from the remediated implementation: bounded eight-slot unauthenticated hello pool, one outstanding hello per peer, release on verification/failure, authority-owned verified lease. These files are byte-for-byte unchanged from the Step 6 baseline:

- `src/DisplayCore.Remote/RemoteServer.TouchEcho.cs`: B4811EE5B8D0D0D7768A2B1F430C2005B868384C9B6831262A8BA4C084B7ECB3
- `tests/DisplayCore.Platform.Windows.Tests/RemoteSecurityReviewTests.cs`: 0688B50DE3A3B51A87C2015D65A81DEDC04D5360097D80AE14AA52A32E7AB097
- `tests/DisplayCore.Platform.Windows.Tests/RemoteTouchEchoTests.cs`: E81E60D86D8CD8BF397C8698F81996AC1A60C657745EAEBE558A3DA4FC5BD8AB

## Verified deletions and their runtime proof

| Classification | Removed item | Evidence beyond test-only references |
|---|---|---|
| Superseded / verified dead | `src/DisplayCore.Remote/RemoteTlsCertificates.cs` — IRemoteTlsCertificates and RemoteTrustInfo | App startup constructs RemoteServer without certificates; listener config is HTTP/1 at the selected IPv4. No DI registration, reflection loader, factory or route consumes the interface/model. Current HTTP-only regression explicitly rejects HTTPS. |
| Superseded / verified dead | `src/DisplayCore.Remote/RemoteTrustProfile.cs` | No production caller, export/download/trust route, desktop trust action or installer consumer. Current product flow intentionally requires no certificate setup. No persisted configuration references this helper. |
| Superseded / verified dead | `src/DisplayCore.Platform.Windows/Remote/WindowsRemoteTlsCertificates.cs` | No startup instantiation, registration or production certificate-provider consumer. Its CNG/public-root path belongs solely to the superseded certificate setup; current Remote authority/store neither loads nor exports it. Removing the code does not delete old user certificates, CNG keys or files. |
| Superseded fixture | TestTlsCertificates and DeleteTestCertificateIdentity | Used only by the four removed TLS/export tests, not by the live HTTP, migration or security tests. |
| Verified dead | CertificateUnavailable startup-message branch | The removed provider was its only producer; reason is not persisted. All current network/settings/bind reasons retained. |
| Superseded | TransientBannerPresentation and its ten-second timing/signature test | Current ShowMessage delegates to the four-second TransientToastPresentation. Ongoing warnings use PageWarningPresenter and page-owned UI; there is no banner timer/signature consumer. Live toast/page-warning coverage retained. |
| Verified dead | Five OpenAdvancedDisplay/OpenNightLight/OpenHdrSettings/OpenColorManagement/OpenDisplayCalibration clicked handlers, five corresponding WindowsShell launch methods, four target constants/properties | No XAML event hookup, delegate subscription, command binding or reflection consumer. Current display handoff remains OpenDisplaySettingsAsync; troubleshooting uses current expanders. The old target-only test assertions were trimmed, while the live display target assertion remains and wallpaper target assertion was added. |
| Verified dead | MainWindow.CreateHotkeyIssue, DisplayCoreIssuePillStyle, DisplayCoreIssueTextStyle | Uncalled factory was the only consumer of these explicit custom keys. Current shortcut status/action rendering remains wired. |
| Verified dead | DisplayCoreUtilityLabelTextStyle, DisplayCoreTopologyFrameStyle, DisplayCoreInfoSurfaceStyle, DisplayCoreTroubleshootingStepStyle, DisplayCoreTroubleshootingBadgeStyle | Declaration-only explicit custom keys after solution-wide XAML/code/resource lookup tracing; not implicit TargetType styles or WinUI-known override names. Current topology, editor and troubleshooting code selects other resources. |
| Verified dead | DisplayCoreWarningSoftBrush and DisplayCoreWarningBorderBrush | Only the removed issue-pill style consumed them. Eight definitions removed across Default/Light/Dark/HighContrast; WarningTextBrush stays for live warning text/actions. |
| Verified dead | WallpaperInteractionState.ClearApplyTargets | No consumer, binding or interface contract; live SelectForApply/CompleteApply/ClearApply/RetainApplyTargets paths remain. |
| Verified dead | HotkeyNavigation.ActionName | No consumer; current action presentation and navigation paths remain. No enum or saved hotkey field removed. |
| Superseded / verified dead | DisplaySettingsCandidate.CreateBaselineRequest | No callers; live normal apply uses CreateRequest and safety restoration uses CreateRevertRequest with provisional-state/stale-state protection. Revert and recovery tests remain. |
| Verified dead | CcdNative.SetDisplayConfigTopology unused P/Invoke overload | No managed caller. Windows resolves EntryPoint only if called; it is not a native callback. Live array-based SetDisplayConfig, profile apply and recovery paths unchanged. |
| Superseded / verified dead | CSS #use-code rule | No matching HTML node or JavaScript-created node; current recovery always keeps name/code visible. Browser tests already assert the old toggle does not exist. |

Exactly three production files removed, no folder removed. Exactly one rename:
`tests/DisplayCore.Platform.Windows.Tests/RemoteTlsTests.cs` → `RemotePairingTests.cs`.
No current HTTP route was deleted because the complete dispatcher allowlist contains no unused legacy route. No live browser JavaScript function was deleted.

## Candidates retained, not claimed as deletions

| Candidate classification | Item / decision |
|---|---|
| Test-only, still required | ConfigureTestTransport and InternalsVisibleTo — scoped internal fixture seam for required admission/HTTP regressions; no production startup or HTTP endpoint exposes it. Removing it would undermine meaningful regression coverage. |
| Test-only legacy branch, retained | DesktopPairing.Token / internal token admission and token-rejection DTO field — not browser authority; production HTTP rejects token submissions. Retained rather than rewriting authority and numerous replay/expiry fixtures during behavior-preserving cleanup. |
| Compatibility, still required | SecureTransportVersion, schema 1, credential/device fields, identity and hostname fields — preserve transport-generation cutover and existing disk documents. The historical name is not evidence of live TLS. |
| Dynamically referenced | WinUI accent/scrollbar/font override keys, implicit styles, XAML-generated App/MainWindow members, COM/native structures, OnLaunched and SafeHandle.ReleaseHandle — framework/native consumers, not dead merely because textual call sites are absent. |
| Dynamically serialized / still required | PairRequest, ClaimRequest, RemoteProfile/State/ApplyResult and same-file private records — live JSON dispatch, interfaces or containing-file consumers. |
| Still required | Logging application contracts and Windows implementation — same descriptive filename across layers, not duplicate implementations. Logger reload, privacy formatter and diagnostic preferences are live. |
| Still required | Native backend interfaces and injected implementations — both live default backend construction and deterministic hardware-independent tests. No fake backend is registered in the App. |
| Still required | Haukcode.Mdns, System.Management, Serilog, logging abstractions, WinUI/build tools and test/coverage packages — codec, adapter/brightness, logging, native UI and test-tool consumers. |
| Still required | Direct project references with direct type consumers — retained even where transitive resolution could currently make one redundant. |
| Historical / still required | Old reports, performance records and icon/reference/generator assets — evidence or maintained build inputs; not deleted as stale production code. |
| Development / still required | Build/launch/package/release scripts, .local/.nuget caches, prior ignored outputs and diagnostic archive — no speculative folder cleanup. Signing optional path still fails explicitly if identity/script absent. No signing script fabricated. |

The whole-solution inventory covered every production C# file, all XAML dictionaries and lookups, four browser assets, all seven project/lock files, native and test seams, startup/tray/lifetime wiring, persistence, tooling and packaging references. A textual reference census flagged 111 containing-file-only type candidates; those are not 111 dead types. Private/native/JSON members were traced before classification. Browser function/selector and XAML-key closure checks found no further demonstrably dead app-owned resources. This is a conservative repository-wide cleanup, not a promise that every possible unused public API has been formally proven absent.

## Dependency consolidation and build references

One existing package reference relocated: QRCoder 1.8.0 from DisplayCore.Remote.csproj to DisplayCore.App.csproj, where MainWindow.RemoteControl renders PngByteQRCode. No version update and no new solution-wide package.

QRCoder, System.Drawing.Common 6.0.0 and Microsoft.Win32.SystemEvents 6.0.0 disappear from each of the Remote, Platform.Windows and Platform.Windows.Tests dependency graphs (nine graph entries removed). They remain in the App graph because QRCoder requires them. The App's resolved package names, versions and content hashes are identical before/after. No solution-wide package or project reference was removed. No duplicate service was consolidated; the package owner is the only consolidation.

SDK default compilation automatically excludes the three deleted source files; no explicit Compile/route/export references need cleanup. All four embedded browser assets remain. MainWindow/App/styles XBF and DisplayCore.pri build successfully; font, icon and third-party-notice content references remain intact. All six PowerShell scripts parse successfully. Package and release scripts, installer identity, content/publish rules and version defaults are unchanged and were not executed. No publish/package/signing/installer acceptance is claimed.

## Compatibility and preserved runtime paths

- RemoteContracts and every persistence store are byte-for-byte unchanged. Profile/display registry/alias/order/hotkey/wallpaper/appearance/startup/diagnostic schema tests remain in the full suites.
- New literal remote-control JSON fixtures cover historical generations 0, 1 and current 2: same ServerId, port, selected adapter/IP, collision hostname, device IDs/metadata/verifiers, enabled preference and one-time cutover. Older-generation credentials are still revoked once; generation-2 credentials authenticate across reload. Previously revoked credentials remain revoked. No plaintext secret enters disk JSON.
- No production profile, display registry, user certificate/key, paired credential or Remote Control configuration was modified by cleanup/tests. Real devices were not paired/revoked. No DHCP or firewall operation.
- RemoteAuthority, HTTP dispatcher, Step 5 hello admission, consent protocol/tests, network controller, discovery identity/hostname and Windows mDNS/catalog code remain unchanged.
- QR, primary Copy/Open .local addressing, validated numeric fallback, selected-Private-IPv4 Kestrel binding, DHCP watcher/reannouncement/withdrawal and host/origin/CSRF policies remain.
- Slide progress, WebSocket route, interaction field and TouchEcho internal/protocol names stay stable. User-visible headings/warnings now say Slide to connect, Connection request or mobile consent; desktop confirmation and all cancellation/expiry/replay/revocation semantics are unchanged.
- Existing profile-only routes and native transaction/recovery path are preserved. Unlisted certificate/trust and remote-approval paths still return 404; obsolete compiled TLS types are absent from rebuilt assemblies.
- HTTP remains unencrypted trusted-LAN transport. No new security guarantee or change to the Step 4 physical-acceptance limitations is implied.

## Exact file-level line comparison

Positive delta means added lines; zero can mean a narrowly changed string or minified selector. Report itself is excluded from this table and accounted for above.

| Path | Before | After | Delta |
|---|---:|---:|---:|
| `docs/Remote-Control-QR-Recovery-Fix.md` | 34 | 36 | +2 |
| `docs/Remote-Control-Touch-Echo-Polish-Roadmap.md` | 89 | 91 | +2 |
| `src/DisplayCore.App/MainWindow.RemoteControl.cs` | 250 | 250 | 0 |
| `src/DisplayCore.Platform.Windows/Remote/WindowsRemoteTlsCertificates.cs` | 150 | 0 | -150 |
| `src/DisplayCore.Remote/DisplayCore.Remote.csproj` | 9 | 8 | -1 |
| `src/DisplayCore.Remote/RemoteStartupFailure.cs` | 47 | 46 | -1 |
| `src/DisplayCore.Remote/RemoteTlsCertificates.cs` | 14 | 0 | -14 |
| `src/DisplayCore.Remote/RemoteTrustProfile.cs` | 36 | 0 | -36 |
| `src/DisplayCore.Remote/Web/app.css` | 13 | 13 | 0 |
| `src/DisplayCore.Remote/Web/index.html` | 17 | 17 | 0 |
| `src/DisplayCore.Remote/Web/touch-echo.js` | 117 | 117 | 0 |
| `src/DisplayCore.Remote/packages.lock.json` | 52 | 30 | -22 |
| `tests/DisplayCore.Platform.Windows.Tests/RemoteTlsTests.cs` → `RemotePairingTests.cs` | 285 | 219 | -66 |
| `tools/Test-RemoteWeb.cjs` | 397 | 399 | +2 |
| `README.md` | 31 | 33 | +2 |
| `src/DisplayCore.App/DisplayCore.App.csproj` | 54 | 55 | +1 |
| `src/DisplayCore.App/MainWindow.Editors.cs` | 1401 | 1384 | -17 |
| `src/DisplayCore.App/MainWindow.xaml` | 776 | 776 | 0 |
| `src/DisplayCore.App/MainWindow.xaml.cs` | 2067 | 2057 | -10 |
| `src/DisplayCore.App/Themes/DisplayCoreStyles.xaml` | 872 | 821 | -51 |
| `src/DisplayCore.App/packages.lock.json` | 298 | 298 | 0 |
| `src/DisplayCore.Application/Hotkeys/HotkeyNavigation.cs` | 79 | 72 | -7 |
| `src/DisplayCore.Application/Presentation/DashboardPresentation.cs` | 341 | 331 | -10 |
| `src/DisplayCore.Application/Presentation/DisplaySettingsCandidate.cs` | 393 | 383 | -10 |
| `src/DisplayCore.Application/Wallpapers/WallpaperLibraryService.cs` | 402 | 400 | -2 |
| `src/DisplayCore.Platform.Windows/Displays/CcdNative.cs` | 218 | 214 | -4 |
| `src/DisplayCore.Platform.Windows/WindowsShell.cs` | 47 | 21 | -26 |
| `src/DisplayCore.Platform.Windows/packages.lock.json` | 135 | 113 | -22 |
| `tests/DisplayCore.Platform.Windows.Tests/DisplaySettingsTests.cs` | 557 | 553 | -4 |
| `tests/DisplayCore.Platform.Windows.Tests/InterfaceWorkflowTests.cs` | 577 | 563 | -14 |
| `tests/DisplayCore.Platform.Windows.Tests/packages.lock.json` | 203 | 181 | -22 |

## Tests and validation

| Check | Final result |
|---|---|
| Locked restore | PASS, no package-version/content-hash changes; NuGetAudit=false for offline/cache graph verification, not a new advisory scan |
| Full Debug build | PASS, 0 warnings / 0 errors |
| Full Release build | PASS, 0 warnings / 0 errors |
| Full Debug suite | 959 passed = Core 65 + Windows/Application 894; 0 failed/skipped |
| Full Release suite | 959 passed = Core 65 + Windows/Application 894; 0 failed/skipped |
| Focused Remote/security rerun | 223 passed; 0 failed/skipped |
| Step 5 security regressions | 14 passed in each full suite; source unchanged |
| Mobile consent / desktop confirmation | 24 passed in each full suite; source unchanged |
| Discovery | 48 passed in each full suite |
| Multi-client backend | 11 passed in each full suite |
| New cleanup compatibility/allowlist | 4 passed in each full suite |
| Browser contract/layout/consent | 213 assertions passed |
| Browser multi-client | 38 assertions passed |
| Combined browser assertions | 251 passed |
| PowerShell build/tooling syntax | 6 scripts passed |
| git diff --check | PASS |
| Supplemental changed/untracked whitespace/conflict scan | PASS |

Focused totals are subsets/reruns, not additions to 959. Test-count arithmetic is exact: 960 minus four obsolete TLS/export tests minus one obsolete banner test plus four compatibility/allowlist cases = 959. Meaningful HTTP-only, old-generation migration, old Secure-cookie/token rejection, consent, replay, expiry, cancellation, revocation and pairing-admission regressions remain.

Validation between batches: first TLS/copy batch 960 Debug and 251 browser assertions; second application-helper batch 959 Debug/Release; final XAML/native/dependency batch complete Debug/Release builds and suites plus Remote/security rerun. Final browser source after selector removal also passes 251.

Initial browser runs were blocked by the sandbox's loopback-network policy, then passed using scoped local-only elevated runs. Source backup initially used ephemeral sandbox Temp; hash-matching source copies were subsequently preserved under the workspace. No product failure was inferred from those tooling restrictions. Browser results use Chromium emulation/synthetic backends, not new physical iPhone acceptance.

## Evidence, recovery and handoff

- Full per-file baseline/after metadata, candidate list and dependency comparisons: `artifacts/step6/cleanup-inventory.json`.
- Final TRX evidence: `artifacts/step6/tests/step6-complete-debug_*.trx`, `step6-complete-release_*.trx`, `step6-remote-security-final.trx`.
- Recoverable pre-cleanup copies: `artifacts/step6/before/` — 235 files verified against baseline SHA-256, including every removed production file and the original mixed test file. Three docs not in the earlier validation source copy are represented by baseline metadata; their only changes are the six added explanatory lines.
- Usual rebuilt Debug executable: `C:/Project/Monitor/src/DisplayCore.App/bin/Debug/net8.0-windows10.0.19041.0/win-x64/DisplayCore.exe`. App was confirmed closed before rebuild and remains unlaunched by this task.
- No commit, push, tag, package, release, version change, UI redesign, credential migration or physical DHCP acceptance.
