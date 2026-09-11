# DisplayCore interface

The adaptive WinUI shell exposes Dashboard, Displays, Profiles, Wallpapers, Hotkeys, and Settings. Wall Archives is not exposed. Settings provides the complete persisted System/Light/Dark preference in `%LOCALAPPDATA%\DisplayCore\settings.json`; the compact shell control offers explicit Light and Dark choices from that same source. If Settings is set to System, the shell reflects the effective Windows theme until an explicit shell choice replaces the preference. Native title-bar colors and dynamic topology/profile surfaces follow the effective theme. High Contrast uses system colors; drawer and refresh animations respect Windows reduced motion.

## Dashboard and Displays

Dashboard uses a responsive two-column desktop composition: topology and selected-display properties on the left, with a vertically scrolling current-first profile list on the right. Geometry still comes from the existing uniformly scaled desktop-coordinate model, including negative positions and portrait rotation. Monitor surfaces contain the entire wallpaper from existing reconciliation observations, with neutral letterboxing when aspect ratios differ; unavailable previews fall back to neutral surfaces. Primary and Selected are explicitly labeled with stable, non-animated selection.

Refresh prevents duplicate manual execution. Relative Updated text appears only after manual refresh in the current session. Its minute timer updates text only; it does not poll discovery or wallpaper services.

Displays uses the same identity-keyed selection, with read-only details, original detected name, current wallpaper preview, and a handoff to `ms-settings:display`. Change Wallpaper opens the existing manager with the selected persistent identity. No direct resolution, refresh-rate, HDR, or arbitrary-arrangement editing is exposed.

Aliases are presentation-only, stored separately in `%LOCALAPPDATA%\DisplayCore\display-aliases.json` by persistent `DisplayIdentity`. Native route changes do not affect them. Names are trimmed, limited to 60 characters, and reject blanks/control characters; Reset restores the detected name. The versioned store uses flushed temporary writes, atomic replacement, and a backup. Unreadable storage is preserved rather than silently overwritten. Aliases never change Windows names, EDID, hardware identity, or profile membership.

## Profiles

Compact rows show a readable topology preview, display count, Current, and Verified when supported by existing presentation state. Active display identities can reuse currently observed wallpaper imagery in the preview without adding it to the profile. Apply uses the shared `ProfileCommandService` and transactional recovery. Rename preserves profile identity and topology; Delete requires confirmation. Both use direct subordinate icon actions. Dashboard offers only quick Apply and Manage Profiles.

New Profile opens a roughly 60/40 drawer; at constrained widths it replaces the list until closed. The 240 ms transition respects reduced motion. All active displays are initially selected. Ordinary checkboxes choose the subset, then the existing profile service captures a fresh snapshot. Names are nonempty, unique, and at most 100 characters. If the current primary is excluded, the deterministic first selected display becomes primary and positions are rebased; unchecked active displays are saved disabled. The schema is unchanged and contains no wallpaper assignments. Creation does not apply. Cancel and Close discard editor state.

## Wallpapers, Hotkeys, and Settings

The T010 library retains image/folder import, search/filter, missing-file handling, identity-targeted application, native readback, and existing assignment/reconciliation. Presentation uses aliases and moves the target panel above the library at narrow widths.

Hotkeys offers Apply Profile, Next Profile, Previous Profile, Open DisplayCore, and Open Wallpapers. See [background utility](background-utility.md) for registration and persistence. The capture editor preserves Tab/Escape navigation.

Settings exposes existing per-user startup registration, shared appearance, fixed close-to-tray lifecycle, logs access, and assembly version. There are no inert update controls or fake configurable tray/close toggles. Online content, arbitrary display editing, configurable lifecycle policies, and a separate wallpaper picker remain deferred.

Screenshots and live smoke helpers belong only in ignored `artifacts/`. Automated tests do not register global shortcuts or mutate displays.
