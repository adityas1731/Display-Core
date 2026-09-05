# Display discovery

Startup manually composes `WindowsDisplayProvider`, the identity/registry decorator and `WindowsDisplayChangeSource` into `DisplayDiscoveryService`. The window requests snapshots from that application service. Core contains domain models and the hardware-independent identity matcher; the application contracts contain no Windows types. No additional runtime packages are required. See [display identity](display-identity.md) for T004's evidence and persistence layer.

## Native queries

- `GetDisplayConfigBufferSizes` and `QueryDisplayConfig` use `QDC_ONLY_ACTIVE_PATHS | QDC_VIRTUAL_MODE_AWARE`. Insufficient-buffer races trigger up to five fresh size/query attempts. Only returned counts are consumed. Source-mode indices, kind, adapter and source IDs are checked before reading the union.
- One record is preserved per active target, including mirrored targets sharing a source. Enumeration IDs are snapshot-local. Adapter LUIDs, source/target IDs, connector instances, monitor/adapter device paths, EDID IDs and flags remain available as labelled diagnostics. They are evidence for a future identity design, not persistent IDs.
- `DisplayConfigGetDeviceInfo` obtains source GDI names, monitor names/paths and adapter paths. Missing metadata is shown as unavailable with an explicit warning for failed API calls. An empty friendly name falls back to the monitor's PnP hardware ID, source name, then enumeration number.
- `EnumDisplayMonitors`/`GetMonitorInfoW` match CCD source names to physical desktop bounds and the primary flag. The calling worker temporarily uses per-monitor DPI awareness and restores its prior context. This matters for drivers that expose a rotated source buffer with different dimensions from the desktop rectangle. Both values are retained in diagnostics. A missing match is surfaced as a warning and falls back to CCD source geometry and the desktop-origin primary convention.
- Refresh frequency retains its exact path numerator/denominator. Zero values mean unknown. This is a configured path rate, not a measurement of instantaneous/variable refresh. Virtual-refresh-rate awareness is not requested in this milestone.

The implementation follows Microsoft's [QueryDisplayConfig contract](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-querydisplayconfig), [target metadata layout](https://learn.microsoft.com/en-us/windows/win32/api/wingdi/ns-wingdi-displayconfig_target_device_name), and [monitor information API](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getmonitorinfow).

## Notifications and UI

A window subclass observes `WM_DISPLAYCHANGE` and device arrival/removal/node-change notifications. The application service applies a 500 ms trailing debounce. The UI marshals back to its dispatcher and allows only one enumeration at a time, retaining one pending refresh. Closing the window cancels discovery, removes the subclass/subscription and disposes the timer. Manual Refresh remains available if notification registration fails.

The page has loading, empty, warning and error states. A failed query clears the old list so stale topology is not presented as current. Diagnostics expand per display and support text selection. Broad device-node notifications can cause harmless refreshes for unrelated hardware.

## Limits

- Only active desktop paths are enumerated, not disconnected/disabled monitors or HMDs.
- Different APIs are not one atomic snapshot; a transition may briefly produce a warning/error until a notification or manual refresh obtains consistent data.
- In clone mode, primary means the primary desktop source; multiple physical targets may share it.
- Output technology is the driver's report, not proof of the whole transport. A USB dock can report HDMI; `IndirectWired` alone does not establish DisplayLink branding. Adapter paths in diagnostics help distinguish these cases.
- T003 manufacturer/model diagnostics remain PnP hardware-code evidence. T004 separately adds validated EDID/device evidence and persistent identity matching. No topology mutation or display settings are implemented.
- A physical unplug/replug test still needs a person at the machine. Synthetic window messages test the notification pipeline but do not prove every driver emits notifications for every transition.

Mapping/ABI tests use managed fixtures and do not call display hardware. Service tests cover notification coalescing, disposal, empty snapshots and error propagation. Run the normal solution restore/build/test commands in the README.
