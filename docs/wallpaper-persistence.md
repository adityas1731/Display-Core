# Wallpaper persistence

DisplayCore associates a wallpaper path with a persistent physical `DisplayIdentity`. The application pipeline is Windows display discovery, identity reconciliation, wallpaper reconciliation, then the UI snapshot. Policy remains in `DisplayCore.Application`; COM and Windows device evidence remain in `DisplayCore.Platform.Windows`.

## Windows API and mapping

The platform provider calls the documented [IDesktopWallpaper interface](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-idesktopwallpaper) from an STA thread. It reads each wallpaper monitor with `GetMonitorDevicePathAt`, verifies attachment with [GetMonitorRECT](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-idesktopwallpaper-getmonitorrect), reads its path with `GetWallpaper`, and applies only with a non-null monitor identifier returned by that API. COM pointers and the COM object are released on the creating STA.

Mapping is deliberately conservative. An active discovery endpoint maps only when exactly one attached wallpaper monitor has either the same normalized monitor-interface path or the same SetupAPI device-instance identity, and that monitor maps back to exactly one active endpoint. Enumeration order, desktop coordinates, friendly names, `DISPLAYn`, CCD source/target IDs, and adapter LUIDs are never wallpaper assignment keys or fallback matching evidence. An unresolved or many-to-one relationship disables capture and restore for that endpoint.

The provider re-discovers displays, re-runs physical identity matching, and re-reads the wallpaper monitor relationship immediately before each write. Only a single Strong or Exact physical match may reach `SetWallpaper`.

## Persistence

Assignments use a separate schema-versioned file:

```text
%LOCALAPPDATA%\DisplayCore\wallpapers.json
```

Each record contains the DisplayCore ID, wallpaper path, first-assigned time, last-confirmed time, and optional last-restored time. A null path represents a remembered no-image choice, not a query failure. The store validates size, schema, unique IDs, paths, and timestamps; uses an exclusive inter-process lock; writes a same-directory temporary file; flushes it; and atomically replaces the registry while retaining `wallpapers.json.bak`. Invalid or future-schema data is reported without rewriting the source file. A failed save is not exposed as successfully captured state.

## Local wallpaper library

The Wallpapers page imports individual local images or recursively discovers supported images in a selected folder. DisplayCore records references to the original files; it does not move, copy, edit, or delete them. The schema-versioned library is stored separately from both physical display identities and per-display assignments:

```text
%LOCALAPPDATA%\DisplayCore\wallpaper-library.json
```

Each library item has a generated library ID, its original absolute path, filename, pixel dimensions, derived landscape/portrait/square orientation, and import time. Loading validates the schema, size, unique IDs and paths, and required metadata. Saves use a flushed same-directory temporary file and atomic replacement. Search is local, case-insensitive, and deterministically ordered by filename and path; orientation filtering uses the recorded dimensions.

Availability is checked against the original path whenever the library is presented or an apply is requested. A renamed, moved, disconnected, or deleted source remains in the library as unavailable rather than being removed or treated as applicable. T010 does not generate thumbnail caches or copy personal images into DisplayCore storage.

The UI targets a persistent DisplayCore `DisplayIdentity`, including known displays that are currently disconnected. Apply is enabled only for a currently connected, trusted physical identity. The workflow validates and decodes the file, asks the existing `IDesktopWallpaper` provider to re-resolve that identity and set the native per-monitor wallpaper, then reads the native state back. Only an exact path confirmation for the intended display updates the existing `wallpapers.json` assignment. Mutation or readback failure never manufactures app-only success, and successful apply starts the existing bounded convergence window.

## Reconciliation rules

Capture and unattended restore require an active, uniquely resolved identity with Strong or Exact confidence and an unambiguous wallpaper-monitor mapping. Probable, ambiguous, insufficient, unavailable, and unmapped observations are diagnostic-only.

On startup or a topology-signature change, saved assignments become trusted desired state. A protected first-pass restore is allowed as soon as an endpoint has both a trusted physical identity and a unique attached `IDesktopWallpaper` mapping; it does not wait for capture stability. The normal reconciler then reads back each result and keeps the complete epoch protected until three consecutive settled observations converge. A late correlated divergence of two or more trusted displays starts a new protected epoch. This explicitly handles Windows reporting a shared/default wallpaper after the first apparently correct restore.

Startup, native display/device notifications, and Windows wallpaper-setting notifications open a bounded convergence window. The first follow-up occurs after 750 ms and later checks are one-shot 1.5-second intervals. Once at least ten seconds have elapsed and three consecutive snapshots are stable, scheduling stops; eleven follow-ups are the hard limit if Windows never converges. This allows prompt restoration when `IDesktopWallpaper` becomes ready or Windows overwrites a wallpaper late without keeping a permanent idle poll. The existing 500 ms event-burst debounce still coalesces callbacks.

A differing wallpaper is accepted as manual intent only outside a protected topology epoch, with no pending restore, and after the same value is repeatedly observed with stable identity and mapping across a six-second confirmation window. A one-off or rapid callback burst is discarded. The repeated stable evidence is primary; time alone can never confirm a change, and the short topology debounce only coalesces event bursts.

Writes are idempotent: a desired path already reported as current is never set again. Each protected epoch tracks apply/readback state and permits at most three writes per display, including a necessary reapply if Windows diverges after a confirmed restore. An unconfirmed or failed write remains blocked and never becomes capture evidence. Missing saved files are retained, warned about, and not retried continuously or replaced with the current wallpaper.

## Global mode and failures

Wallpaper position is read and shown diagnostically but is not changed. T005 pauses management for Span, slideshow, disabled-background, or remote-session states rather than interfering with them. A solid-color/no-image result is distinct from a failed query; T005 remembers a stable manual no-image choice but does not issue a global clear operation.

Wallpaper COM, mapping, registry, or apply failures add warnings to the display snapshot. Display discovery and persistent identity resolution continue.

## Known limitations

- The local library is path-based. T010 does not relocate missing files, generate managed copies, compare image content, edit/crop/transcode images, or provide slideshows and scheduling.
- Wall Archives browsing, downloading, accounts, online search, and metadata synchronization remain deferred.
- `IDesktopWallpaper` exposes a global position mode; T005 does not emulate per-monitor crop or style behavior.
- Multiple simultaneous differing assignments are treated as topology-induced divergence. This favors preservation over interpreting a bulk manual edit as independent intent.
- A wallpaper is stored by file path. If another application replaces the contents at that path, DisplayCore cannot distinguish that from the same assignment.
- Windows can change topology between final revalidation and `SetWallpaper`; the provider minimizes but cannot make the cross-API sequence atomic.
- Windows can paint or later replace wallpaper independently of DisplayCore. There is no first-paint guarantee; measured behavior is below.
- Synchronous COM calls cannot be interrupted or given a hard timeout after entering Windows. Cancellation is honored between calls; each batch creates and releases its own STA/COM instance.
- Run one DisplayCore instance during wallpaper management. The file lock serializes registry transactions; it does not coordinate the in-memory reconciliation phases of independent app instances.

## Validation

Hardware-independent tests cover first capture, stable manual candidates, topology churn, late common-wallpaper regression, bounded restore/readback, ambiguity, failures, missing files, persistence safety, mapper behavior, and STA execution. Real-machine validation uses a Lenovo internal panel, Samsung Odyssey G5, and portrait Dell P2422H through DisplayLink; its final observations are recorded in the T005 review report.

### Delayed regression and first-paint timing (2026-09-05)

The original code removed a display's pending operation on its first successful readback and accepted the next differing path immediately as manual intent. That policy could overwrite a trusted assignment with a late Windows observation. Tests now model the three-display restore, confirmation, late common-image report, and subsequent callbacks; assignments remain distinct and callbacks with correct paths cause no additional writes. Protected convergence and a confirmed manual candidate close that failure window. A controlled live test also demonstrated that two rapid callbacks could accept sequential changes too early; the candidate now requires repeated observations spanning six seconds.

The user's `All 3 -> Main -> All 3` workflow confirms that Windows can change its wallpaper state after it initially reports the correct distinct paths. The early-restore app trace, `artifacts/t005-app-early-restore.jsonl` (local/ignored), records this return:

| UTC timestamp | From return notification | Observed event |
| --- | ---: | --- |
| 16:51:11.625582 | 0 ms | Native display notification |
| 16:51:12.144656 | 519 ms | Discovery started after the existing debounce |
| 16:51:12.168559 | 543 ms | Returning Dell resolved at Exact confidence; Lenovo also Exact by +543 ms |
| 16:51:12.338267 | 713 ms | No attached wallpaper monitor mapping for any of the three endpoints |
| 16:51:12.932375 | 1,307 ms | First observed valid mappings; all three current paths equal their saved paths |
| 16:51:13.670991 | 2,045 ms | Mappings remain valid; all three paths still correct; no write needed |
| 16:51:14.832815 | 3,207 ms | First observed shared Dell image on Samsung and Lenovo |
| 16:51:14.833928 | 3,208 ms | Samsung restore entered the provider |
| 16:51:14.847791 | 3,222 ms | Samsung provider returned success |
| 16:51:14.848934 | 3,223 ms | Lenovo restore entered the provider |
| 16:51:14.855867 | 3,230 ms | Lenovo provider returned success |
| 16:51:17.257237 | 5,632 ms | Next scheduled readback observed all three correct paths |

The events historically labeled `SetWallpaper call/complete` bracket the provider, including physical identity and mapping revalidation; they are not timestamps taken inside COM. The actual call lies within that interval. Likewise, `GetWallpaper` readback measures the API's reported path, not a captured desktop frame. The first visibility in CCD is bounded by discovery start/completion, not measured at the instant a screen lights up.

Mapping was unavailable at +713 ms and first observed ready at +1,307 ms: a 594 ms sampling interval, not proof of the precise instant Windows made it ready. The gap from resolved identity to first observed mapping was 764 ms. Crucially, the API subsequently reported the correct paths twice before reporting the common image. The visual flash therefore cannot be attributed solely to mapping readiness or to the topology stability guard. The restore decision followed the first observed mismatch by about 1 ms; the two provider operations completed in about 22 ms combined. Sampling/debounce and Windows API calls still contribute latency, and the exact first paint was not captured.

The preceding settled-only run took 5.334 s from return notification to entering restoration; a valid mismatch had already been observed 3.010 s earlier. First-pass restoration removes that deliberate wait and the repeated run entered restoration at +3.208 s, but the user still saw a shared/default flash lasting roughly 1-2 s. These are separate runs, not a controlled proof of a 2.126 s visual improvement. **Flash elimination is not achieved.** Correct distinct assignments do persist and recover.

The documented wallpaper APIs offer monitor enumeration, attachment checks, reads, and writes, but no transaction with display activation or compositor first paint. Cached detached IDs, coordinates, and speculative writes would not guarantee the correct physical target or prevent a later Windows write. T005 keeps attachment/identity checks, no-op behavior for already-correct paths, protected convergence, and bounded retries. No additional speculative mapping or topology mutation is used to chase zero flash.

### Physical assignments and dock reconnect

All three displayed and saved paths agreed before and after reconnect; all identities resolved at Exact confidence. Paths below are actual local validation data, not product defaults.

| Physical display | DisplayCore ID | Wallpaper file |
| --- | --- | --- |
| Lenovo internal BOE0C8C | `e615936f-a0e7-4753-9e2b-cd3e7920f442` | `c:\users\aditya\pictures\watch-dogs-2-dedsec-hello-world-art.jpg` |
| Samsung Odyssey G5 | `d1a6a34a-7719-4ce6-a0cc-bfddd6d5bee6` | `c:\users\aditya\pictures\torii-of-peace-at-lake-ashi-japan.jpg` |
| Dell P2422H portrait | `6d4f4cf6-181a-4fdf-a572-6d8619a6005f` | `C:\Users\Aditya\AppData\Local\Packages\Microsoft.Windows.Photos_8wekyb3d8bbwe\LocalState\PhotosAppBackground\ghost-of-tsushima-rainy-night-scene.png` |

The exact interface mappings were unchanged before/after both the all-three workflow and the dock reconnect:

```text
Lenovo:  \\?\DISPLAY#BOE0C8C#5&35d37f14&0&UID512#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}
Samsung: \\?\DISPLAY#SAM74A7#5&a092ce&0&UID4353#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}
Dell:    \\?\DISPLAY#DELA1C5#a&3353019&0&UID256#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}
```

The user disconnected the DisplayLink dock, waited at least ten seconds, reconnected it, and confirmed Dell had the correct wallpaper. The trace observed only Lenovo/Samsung at 16:53:01.167 UTC, then all three at 16:53:24.688. Dell resolved to its existing ID at Exact confidence at 16:53:24.543; its wallpaper mapping was initially unavailable, then available at 16:53:25.992. Its saved image was already current, so the engine correctly issued no wallpaper write. Lenovo/Samsung remained correct, all three assignments were retained, and subsequent observations remained correct for more than two minutes. This physical reconnect validates retention and idempotence; the topology-switch trace and fake-provider tests separately validate actual restoration of wrong paths.

The final WinUI validation changed only Dell's image through a separate COM setter, simulating an external/manual change. The running app captured it after the confirmation window while Samsung/Lenovo assignments stayed unchanged. Dell was then returned to its original image through the same external setter and the app captured that choice. After completely closing and restarting the app, all three physical IDs, stored paths and current wallpaper paths still matched. Manual Refresh and automatic polling passed; all 21 wallpaper diagnostic fields were present, each restore state was Current, all warnings were None, and global Fill remained unchanged. The development app was closed afterward for the final solution checks. Missing-file failure cases used isolated fixtures; no useful wallpaper file was deleted.

Final solution checks: `dotnet restore DisplayCore.sln` succeeded; `dotnet build DisplayCore.sln --no-restore --configuration Debug` succeeded with zero warnings and errors; `dotnet test DisplayCore.sln --no-build --configuration Debug` passed all 116 tests (43 Core, 73 Windows/Application integration-style cases; zero failed or skipped). T005 adds 35 cases to the 81-test baseline. Initial DLL-lock build failures were resolved by closing the development app, and intermediate test/code failures were corrected before this final run.

### Diagnostics

Detailed reconciliation decisions remain available through the in-memory `IWallpaperDecisionSink` abstraction for focused automated tests. Production diagnostics use the centralized local logger described in `diagnostic-logging.md`.
