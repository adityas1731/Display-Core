# Background utility

DisplayCore runs as a single-instance Windows background utility. A normal launch opens the existing main window; launching with `--background` initializes display, wallpaper, tray, and hotkey services without initially showing the window. A second normal launch redirects activation to the running instance, while a second background launch exits without opening another tray icon.

Closing the main window hides it and leaves DisplayCore active in the Windows notification area. **Open DisplayCore** restores the same window. **Exit DisplayCore** is the explicit shutdown path and removes the tray icon, unregisters global hotkeys, disposes native listeners, and flushes diagnostic logging.

The tray menu lists profiles from the profile store dynamically. Tray and hotkey requests share the same Application-layer command path and call `DisplayProfileService`, so T007 native validation, verification, and rollback remain in effect. A successful request is quiet and can be marked as the last successfully applied profile. Failures and rollbacks produce concise notifications; detailed diagnostics remain in the local log.

**Start with Windows** stores one per-user `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` value whose command is the fully quoted current executable path followed by `--background`. It does not require administrator rights and can be toggled from the tray.

Global hotkey bindings are stored by persistent profile GUID in `%LOCALAPPDATA%\DisplayCore\hotkeys.json`. Duplicate gestures are rejected, missing-profile bindings are skipped safely, and Windows registration conflicts are reported without preventing the app from running. T008 intentionally defines no default shortcuts. The service and persistence APIs support assigning and clearing bindings; the polished binding editor is deferred to the T009 UI work, so users are not expected to edit the JSON file manually.
