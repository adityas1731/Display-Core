# Display profiles

DisplayCore profiles store a name and desired state for physical `DisplayIdentity` values: enabled/primary state, desktop position, resolution, rational refresh rate, and orientation. They do not contain wallpaper paths or Windows route identifiers such as `DISPLAYn`, source/target IDs, adapter LUIDs, or enumeration order.

Profiles are stored separately at `%LOCALAPPDATA%\DisplayCore\profiles.json` using schema version 1. The defensive store validates profile IDs, case-insensitive unique names, display identities, topology invariants, modes, orientation, and timestamps. It holds an exclusive lock while a session is open, writes and flushes a same-directory temporary file, atomically replaces the registry, and retains `profiles.json.bak`. Corrupt, oversized, or future-schema files are reported and preserved.

## Apply pipeline

Before mutation, Application validates that at least one display is enabled, exactly one enabled display is primary at `(0,0)`, identities are unique, and all saved modes are structurally representable. It obtains the persistent known-display registry and asks the Windows adapter to resolve the profile.

The adapter reads `QDC_ALL_PATHS | QDC_VIRTUAL_MODE_AWARE`, joins every available CCD target to fresh SetupAPI/EDID evidence, and runs the same conservative `DisplayIdentityMatcher` used by discovery. Missing and ambiguous required displays fail without calling `SetDisplayConfig`. Current CCD source/target IDs and adapter LUIDs are used only after physical identity resolution to construct the live route; they are never persisted.

Enabled targets are assigned collision-free current CCD sources. DisplayCore supplies source position/resolution, refresh rational, and rotation, then calls `SetDisplayConfig` with:

```text
SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_VALIDATE | SDC_VIRTUAL_MODE_AWARE
SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_APPLY | SDC_SAVE_TO_DATABASE | SDC_VIRTUAL_MODE_AWARE
```

`SDC_ALLOW_CHANGES` is deliberately omitted: Windows must validate the requested configuration rather than silently substitute a mode. After apply, DisplayCore independently rediscovers active displays, resolves their persistent identities, and compares count, membership, primary state, positions, resolution, rational refresh, and orientation. A mismatch returns `PartiallyApplied`; an API failure returns `Failed`; unresolved required hardware returns `Unavailable` or `Ambiguous`.

Profile transitions arm wallpaper topology protection before mutation and restart the bounded event-driven convergence window afterward. Profiles never own or duplicate wallpaper assignments. There is no permanent polling timer.

## Current limitations

- Automatic rollback is reserved for T007. If Windows accepts a configuration that fails post-apply verification, DisplayCore reports `PartiallyApplied` and does not issue repeated topology changes.
- Profile restoration currently targets progressive desktop scan modes. Interlaced scan-line ordering is not persisted in the T006 profile schema and is therefore not guaranteed to round-trip faithfully.
- Mirrored targets that require sharing one CCD source are not constructed by T006; route selection requires a distinct source for each enabled physical display.
- DisplayCore must be open to apply profiles and perform wallpaper convergence.
- The minimal profile UI supports saving/overwriting by name, applying, listing, and deleting. It is intentionally not the final interface.
