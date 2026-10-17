# Remote Control — network configuration / startup fix

Local, uncommitted and unreleased. No version, dependency, installer, packaging, firewall or Windows network-category changes.

## Original cause, established before changing behavior

The machine's only connected physical LAN is **Wi-Fi / RZ616 Wi-Fi 6E 160MHz**, interface index 5, adapter ID `{18E84213-0AAE-4DCC-A347-4EF886AAEB82}`. It has `192.168.1.153/24`, a default gateway at `192.168.1.1`, route metric 0 and interface metric 35. **Windows NetworkCategory is Public**, not Private. A private-range IPv4 address alone does not make a Windows network trusted.

The original `WindowsRemoteNetworkCatalog.PrivateAdapters()` accepted only NLM category 1 (Private). Consequently the Wi-Fi was filtered out, discovery returned zero eligible choices, and `RemoteControlController.ConfigureAsync()` threw at `enabled && candidate is null`, with the message “Select a private Wi-Fi or Ethernet address first.” MainWindow replaced that with a generic port/network warning and logged only the exception type. **Kestrel startup was never reached.** This was not a port conflict or an observed firewall rejection.

Read-only `Get-NetAdapter`, `Get-NetConnectionProfile`, `Get-NetIPAddress`, `Get-NetRoute`, `Get-NetIPInterface`, WMI physical-adapter classification and `Get-NetTCPConnection` established the following state on 2026-10-10:

| Interface | Status / address | Classification / rejection |
| --- | --- | --- |
| Wi-Fi, RZ616 | Up, `192.168.1.153/24`, gateway present | Physical PCI, **Public → NetworkCategoryPublic** |
| Ethernet, Realtek PCIe | Down, `169.254.165.8/16` | Physical PCI, disconnected / APIPA |
| Ethernet 2, Lenovo USB | Down, `169.254.87.19/16` | Physical USB, disconnected / APIPA |
| Ethernet 4, VirtualBox host-only | Up, `192.168.56.1/24`, no gateway | Virtual ROOT adapter, rejected |
| Wi-Fi Direct virtual adapters | Down, APIPA | Virtual, rejected |
| Loopback | Up, `127.0.0.1/8` | Not a LAN bind candidate |

Hidden Windows WAN miniport/tunnel adapters were also inventoried; none supplied an eligible physical Private LAN. **No Cloudflare WARP adapter was present** in this snapshot. WARP/VPN/Hyper-V exclusion without excluding physical Wi-Fi is covered by independent simulated-candidate tests; no claim of live WARP routing validation is made.

Persisted Remote Control settings were Off, interface/address unset, port **48721**. That port had no listening endpoint. Only non-secret configuration fields and relevant `REMOTE` failure log lines were inspected; credential/device hashes and pairing material were not printed.

## Changes

- Discovery now produces desktop-only candidate diagnostics: alias, description, interface type/status, Windows category, IPv4/prefix, default-gateway presence and rejection reason. Unchanged snapshots are not repeatedly logged every five seconds.
- Physical PCI/USB hardware, Up state, preferred usable RFC1918 IPv4, supported prefix and **Windows Private** category remain mandatory. Public/domain/unknown/ambiguous categories, APIPA, loopback, virtual/VPN/tunnel/WARP/WSL/Docker are rejected. Gateway presence orders the selector but never overrides the trust checks or silently chooses between multiple LANs.
- A failing address/category query on one adapter does not hide unrelated healthy physical adapters. Unknown or conflicting classification on the affected adapter still fails closed.
- One safe choice is visibly auto-selected. Multiple choices need selection unless an already-selected stable adapter has one unambiguous current address. A stale adapter clears the visible selection; no different-adapter fallback. DHCP refresh on the same adapter updates the persisted address hint and actual URL.
- Startup failures have stable reasons: `NoEligiblePrivateLanAddress`, `SelectedInterfaceMissing`, `SelectedAddressUnavailable`, `SelectionRequired`, `NetworkCategoryPublic`, `NetworkDiscoveryFailed`, `InvalidPort`, `PortInUse`, `BindAccessDenied`, `BindFailed`, `ServerStartupFailed`, `SettingsUnavailable`.
- Port preflight checks the intended endpoint and IPv4/IPv6 wildcard conflicts; it does not open a reservation socket, alter firewall rules or choose a new port. Kestrel errors still handle the preflight-to-bind race. Wrapped [SocketError values](https://learn.microsoft.com/en-us/dotnet/api/system.net.sockets.socketerror?view=net-8.0) and Kestrel's [AddressInUseException](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.connections.addressinuseexception?view=aspnetcore-8.0) are classified without exposing raw exception text.
- Added `REMOTE network_selected`, `configuration_invalid`, `bind_starting`, `bind_succeeded`, `bind_failed` diagnostics, including reason/address/port and exception type where useful. No tokens, cookies, CSRF values or pairing secrets are logged.
- Settings explains Public-network rejection with a manual Windows Settings help path, shows requested On separately from actual Running, exposes Retry / Rediscover, and permits correcting network/port while unavailable. Address/open/copy/pair controls remain disabled without a live listener. Off rediscovery never enables Remote Control.
- Off denies admission immediately and persists the disabled preference before rediscovery. The watcher also checks the current Off intent: a failed settings save cannot reopen the old listener in the current process. A failed save is reported, not misrepresented as a persisted change.

No remote API permissions, profile mutation/rollback semantics, CSRF/authentication, pairing rules or LAN peer/Host restrictions were broadened. Binding remains exact IPv4, never `0.0.0.0`, `::`, Public networks or tunnel adapters.

## Files in this fix

- `src/DisplayCore.Application/Remote/RemoteContracts.cs`: optional structured exception reason.
- `src/DisplayCore.Platform.Windows/Remote/WindowsRemoteNetworkCatalog.cs`: classified snapshots / logging / isolated adapter queries.
- `src/DisplayCore.Remote/RemoteNetwork.cs`: reusable candidate classification and Private selector labels.
- **New** `src/DisplayCore.Remote/RemoteStartupFailure.cs`: safe failure presentation / socket mapping / port preflight.
- `src/DisplayCore.Remote/RemoteControlController.cs`: fresh selection, DHCP hints, retry, truthful failure state, Off-intent guard.
- `src/DisplayCore.Remote/RemoteServer.cs`: bind preflight / structured startup diagnostics.
- `src/DisplayCore.App/MainWindow.RemoteControl.cs` and `MainWindow.xaml`: reason-specific UI, selector and retry.
- `tests/DisplayCore.Platform.Windows.Tests/RemoteControlTests.cs`: discovery/startup/retry/lifecycle regressions and actual-machine diagnostics.
- This report and a cross-reference in the Phase 1 report.

The pre-existing local Phase 1 implementation remains uncommitted. The unrelated diagnostic ZIP and `docs/performance/` remain untouched.

## Verification and remaining machine acceptance

Final verification on 2026-10-10:

- Debug and Release builds: **0 warnings, 0 errors** each.
- Full Debug and Release suites: **849 passed, 0 failed, 1 skipped** each (65 Core passed; 784 Platform.Windows passed plus the one skipped real-bind check).
- Remote focused suite: **111 passed, 0 failed, 1 skipped**, 112 total cases.
- Mobile browser regression: **64 assertions passed** across all four phone sizes, using loopback-only mocks, not physical phones.
- `git diff --check` passed. HEAD remains `58ad00974fa1f94bee1d6de5f26a0e0ecaf3628f`; no commit or release action.

New tests cover Wi-Fi/Ethernet; WARP/VPN/Hyper-V alongside Wi-Fi; Public, APIPA and no active adapters; singleton/multiple/stale selection; DHCP; occupied/available port; invalid port; wrapped socket/startup failures; retry; and failed Off persistence.

The real Windows catalog was exercised with temporary **in-memory** preferences and a fake listener. It logged:

```text
REMOTE network_candidate_rejected interface=Wi-Fi description=RZ616 Wi-Fi 6E 160MHz type=Wireless80211 status=Up category=Public address=192.168.1.153 prefix=24 gateway=Present reason=NetworkCategoryPublic
Actual enable denied before listener: reason=NetworkCategoryPublic
```

No network was selected for binding, no listener was started, and port 48721 remained unbound. No wildcard or WARP listener exists. This demonstrates the correct rejection and specific diagnosis, **not successful LAN startup**.

The old real-bind regression test incorrectly treated any available RFC1918 address as a trusted synthetic LAN. It now uses the actual Windows-qualified catalog. While this machine remains Public, that test is explicitly skipped rather than bypassing the boundary just to turn it green.

To finish actual-listener acceptance, the user must first mark the connected network **Private manually, only if it is a trusted LAN**:

Windows Settings → Network & internet → Wi-Fi → connected network → Network profile type → Private.

Then exit the old DisplayCore tray instance, open the updated Debug executable, Settings → Remote Control → Retry/enable. Confirm the chosen current Wi-Fi address and `Running`, request its URL locally, and inspect `Get-NetTCPConnection -LocalPort 48721 -State Listen`: only the intended physical Private LAN IPv4 should be bound. Repeat occupied-port/retry and phone pairing/revocation tests. Do not allow Public-network firewall access, disable WARP speculatively or port-forward. Physical phone testing and successful live Private-LAN binding remain unverified until those steps are performed.
