# DisplayCore

DisplayCore is a Windows monitor and wallpaper management project under development. The repository currently contains the solution architecture and a minimal WinUI 3 application shell.

## Projects

- `DisplayCore.App` — WinUI 3 desktop application
- `DisplayCore.Core` — platform-independent domain code
- `DisplayCore.Application` — application workflows
- `DisplayCore.Platform.Windows` — Windows-specific integrations
- `DisplayCore.Core.Tests` — unit tests for the Core project

## Build

On Windows with the .NET 8 SDK installed:

```powershell
dotnet restore DisplayCore.sln
dotnet build DisplayCore.sln --no-restore
dotnet test DisplayCore.sln --no-build
dotnet run --project src/DisplayCore.App/DisplayCore.App.csproj
```
