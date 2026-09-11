# Background utility

DisplayCore runs as a single-instance Windows background utility. A normal launch opens the existing main window; launching with `--background` initializes display, wallpaper, tray, and hotkey services without initially showing the window. A second normal launch redirects activation to the running instance, while a second background launch exits without opening another tray icon.

Closing the main window hides it and leaves DisplayCore active in the Windows notification area. **Open DisplayCore** restores the same window. **Exit DisplayCore** is the explicit shutdown path and removes the tray icon, unregisters global hotkeys, disposes native listeners, and flushes diagnostic logging.

The tray menu lists profiles from the profile store dynamically. Tray and hotkey requests share the same Application-layer command path and call `DisplayProfileService`, so T007 native validation, verification, and rollback remain in effect. A successful request is quiet and can be marked as the last successfully applied profile. Failures and rollbacks produce concise notifications; detailed diagnostics remain in the local log.

**Start with Windows** stores one per-user `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` value whose command is the fully quoted current executable path followed by `--background`. It does not require administrator rights and can be toggled from the tray.

Global hotkeys reuse Windows `RegisterHotKey` / `WM_HOTKEY`; no low-level hook or administrator privilege is required. The Hotkeys page supports Apply Profile (persistent profile GUID), Next Profile, Previous Profile, Open DisplayCore, and Open Wallpapers. Next/Previous use case-insensitive name ordering with an ID tie-break and wrap at the ends. Profile actions use the shared transactional command path. There are no default shortcuts.

Bindings have their own stable GUID and are stored in `%LOCALAPPDATA%\DisplayCore\hotkeys.json` schema 2; schema 1 profile-only bindings migrate on the next save. Persistence remains atomic. The editor captures modifiers and a key, rejects duplicate/incomplete gestures, and reports Windows conflicts inline. A replacement is registered before the old shortcut is removed; registration or persistence failure preserves the old binding. Status reflects actual registration (Active, Conflict, or Unavailable). Capture focus suppresses action dispatch. Shutdown unregisters all bindings.
