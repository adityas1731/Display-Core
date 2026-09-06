# Diagnostic logging

DisplayCore writes local diagnostic logs to `%LOCALAPPDATA%\DisplayCore\logs`. Logs use daily rolling, a 10 MiB per-file limit, and size-based rolling; at most seven files are retained. This is a file-count policy, not a guarantee of seven days of history. Debug builds record Debug and higher messages, while Release builds record Information and higher messages.

Each human-readable entry includes a millisecond timestamp, level, process-session identifier, component category, and message. Diagnostics cover application startup, display discovery and identity decisions, profile validation/application/recovery with transaction correlation IDs, topology notifications, and meaningful wallpaper capture, restore, and convergence events. Transient CCD route identifiers may appear as diagnostic metadata but are never treated as persistent display identity.

Logs may contain monitor names, DisplayCore IDs, display modes, topology metadata, and wallpaper filenames. They should not contain credentials, complete EDID blobs, registry dumps, or Information-level full wallpaper paths. Logs remain local and are not uploaded.

If the log directory or file cannot be created, DisplayCore continues without persistent logging.
