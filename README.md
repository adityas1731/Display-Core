# DisplayCore

DisplayCore is a Windows monitor and wallpaper management project under development. The WinUI 3 app discovers active displays, remembers their identities in a local per-user registry, shows configuration and identity diagnostics, and refreshes on display-change notifications.

## Projects

- `DisplayCore.App` — WinUI 3 desktop application
- `DisplayCore.Core` — platform-independent domain code
- `DisplayCore.Application` — application workflows
- `DisplayCore.Platform.Windows` — Windows-specific integrations
- `DisplayCore.Remote` — authenticated, profile-only HTTP control on a selected Private LAN, with stable local discovery
- `DisplayCore.Core.Tests` — unit tests for the Core project
- `DisplayCore.Platform.Windows.Tests` — hardware-independent native mapping and discovery-service tests

## Build

On Windows with the .NET 8.0.424 SDK (or a later 8.0.4xx patch) installed, as specified by `global.json`. The current app targets x64. Check `dotnet --list-sdks`; installing only the .NET runtime is insufficient.

```powershell
dotnet restore DisplayCore.sln
dotnet build DisplayCore.sln --no-restore
dotnet test DisplayCore.sln --no-build
dotnet run --project src/DisplayCore.App/DisplayCore.App.csproj
```

In Visual Studio, open `DisplayCore.sln` and select `DisplayCore.App` as the startup project. See [display discovery notes](docs/display-discovery.md) for API choices and current limitations.

See [display identity notes](docs/display-identity.md) for matching confidence and registry safety. Display identities, per-display wallpaper assignments, and display profiles are stored separately under `%LOCALAPPDATA%\DisplayCore`; see [wallpaper persistence notes](docs/wallpaper-persistence.md).
See [display profile notes](docs/display-profiles.md) for profile capture, persistence, identity resolution, native validation, and current limitations.
See [diagnostic logging notes](docs/diagnostic-logging.md) for local log location, retention, levels, and recorded metadata.
See [background utility notes](docs/background-utility.md) for notification-area operation, Start with Windows, single-instance behavior, and global profile hotkeys.
See [display interface notes](docs/display-interface.md) for topology visualization, selection, profile previews, and the current editing boundaries.
See [Step 6 cleanup inventory](docs/Repository-Cleanup-Step-6.md) for the current Slide to connect flow, preserved compatibility and verified cleanup. Earlier implementation/acceptance documents are historical evidence, not current UI specifications.
