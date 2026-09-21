using System.Runtime.InteropServices;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Core.Displays;
using DisplayCore.Platform.Windows.Displays;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Platform.Windows.Wallpapers;

public sealed class WindowsWallpaperProvider : IWallpaperProvider
{
    private readonly ILogger<WindowsWallpaperProvider> _logger;
    private readonly IWindowsWallpaperKindReader _kindReader;

    public WindowsWallpaperProvider(ILogger<WindowsWallpaperProvider>? logger = null)
        : this(new WindowsWallpaperKindReader(), logger) { }

    internal WindowsWallpaperProvider(IWindowsWallpaperKindReader kindReader,
        ILogger<WindowsWallpaperProvider>? logger = null)
    {
        _kindReader = kindReader;
        _logger = FailureIsolatedLogger.Wrap(logger);
    }

    public bool FileExists(string path) => File.Exists(path);

    public Task<WallpaperInspection> InspectAsync(IReadOnlyList<DisplayEntry> displays, CancellationToken cancellationToken = default)
        => WallpaperSta.RunAsync(() => WallpaperSta.WithDesktop(api =>
        {
            var desktop = new DesktopWallpaperApi(api);
            var mode = ReadMode(desktop, _kindReader.ReadBackgroundType());
            var enumeration = ReadMonitors(desktop, cancellationToken);
            var observations = displays.Select(display =>
            {
                var mapping = WallpaperMonitorMapper.Map(display, displays, enumeration.Monitors,
                    enumeration.TransientEntries > 0);
                return mapping.Monitor is { } monitor
                    ? new WallpaperObservation(display.Display.EnumerationId, monitor.State, monitor.Path, mapping.Evidence, monitor.Warning, monitor.Id)
                    : new WallpaperObservation(display.Display.EnumerationId,
                        mapping.IsTransient ? WallpaperReadState.Transient : WallpaperReadState.Unmapped,
                        null, mapping.Evidence, mapping.Evidence);
            }).ToArray();
            return new WallpaperInspection(observations, mode.Description, mode.CanManage, mode.Warning,
                mode.DesktopState);
        }), cancellationToken);

    public Task ApplyExplicitAsync(DisplayEntry display, string path, CancellationToken cancellationToken = default) =>
        ApplyExplicitCoreAsync(display, path, cancellationToken);

    private async Task ApplyExplicitCoreAsync(DisplayEntry display, string path, CancellationToken cancellationToken)
    {
        if (!WallpaperReconciliationService.IsEligible(display) || !Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new WallpaperException("Restore rejected: untrusted identity or wallpaper file unavailable.");
        DisplaySnapshot fresh;
        try { fresh = await new WindowsDisplayProvider().GetDisplaysAsync(cancellationToken); }
        catch (DisplayDiscoveryException exception) { throw new WallpaperException("Cannot revalidate display before wallpaper restore: " + exception.Message, exception); }
        // Re-resolve the physical identity immediately before the COM operation; stale routes are never trusted.
        var expected = new KnownDisplay(display.Identity!.Id!.Value, display.Display.Name, display.IdentityEvidence,
            display.Identity.Confidence, fresh.CapturedAt, fresh.CapturedAt, display.ConnectionEvidence);
        var result = new DisplayIdentityMatcher().Reconcile(fresh.Displays.Select(e => new DisplayObservation(e.Display, e.IdentityEvidence, e.ConnectionEvidence)).ToArray(), [expected], fresh.CapturedAt);
        var candidates = fresh.Displays.Where((_, i) => result.Resolutions[i].Id == expected.Id
            && result.Resolutions[i].Confidence is IdentityConfidence.Exact or IdentityConfidence.Strong).ToArray();
        if (candidates.Length != 1) throw new WallpaperException("Restore cancelled: physical identity is no longer uniquely trusted.");
        await WallpaperSta.RunAsync(() => WallpaperSta.WithDesktop(api =>
        {
            var desktop = new DesktopWallpaperApi(api);
            var mode = ReadMode(desktop, _kindReader.ReadBackgroundType());
            if (!mode.CanManage && mode.State != WallpaperNativeState.Slideshow)
                throw ModeUnavailable(mode);
            var enumeration = ReadMonitors(desktop, cancellationToken);
            var mapping = WallpaperMonitorMapper.Map(candidates[0], fresh.Displays, enumeration.Monitors,
                enumeration.TransientEntries > 0);
            if (mapping.Monitor is not { State: WallpaperReadState.Image or WallpaperReadState.NoImage } monitor)
                throw mapping.IsTransient
                    ? new WallpaperTransientException("Wallpaper monitor mapping is temporarily unavailable while Windows reconnects displays.")
                    : new WallpaperException("Restore cancelled: " + mapping.Evidence);
            _logger.LogInformation(
                "Wallpaper mutation requested; origin=Explicit; target={DisplayName}; currentState={WallpaperState}; desiredFile={WallpaperFile}.",
                display.Display.Name, mode.Description, SafeFileName(path));
            try
            {
                var mutation = ApplyAndVerify(desktop, mode, monitor.Id, monitor.Path, path,
                    cancellationToken);
                _logger.LogInformation(
                    "Wallpaper mutation {MutationResult}; origin=Explicit; target={DisplayName}; verification=Succeeded; resultingState={WallpaperState}; desiredFile={WallpaperFile}.",
                    mutation.Performed ? "performed" : "skipped (native wallpaper already matched)",
                    display.Display.Name, mutation.ResultMode.Description, SafeFileName(path));
            }
            catch (WallpaperException exception)
            {
                _logger.LogWarning(exception,
                    "Wallpaper mutation failed; origin=Explicit; target={DisplayName}; currentState={WallpaperState}; desiredFile={WallpaperFile}.",
                    display.Display.Name, mode.Description, SafeFileName(path));
                throw;
            }
            return true;
        }), cancellationToken);
    }

    internal static WallpaperMutationResult ApplyAndVerify(IDesktopWallpaperApi desktop, WallpaperMode mode,
        string monitorId, string? currentPath, string requestedPath,
        CancellationToken cancellationToken = default)
    {
        if (!mode.CanManage && mode.State != WallpaperNativeState.Slideshow)
            throw ModeUnavailable(mode);
        cancellationToken.ThrowIfCancellationRequested();
        var performed = mode.State == WallpaperNativeState.Slideshow
            || !string.Equals(currentPath, requestedPath, StringComparison.OrdinalIgnoreCase);
        if (performed)
            Check(desktop.SetWallpaper(monitorId, requestedPath), "SetWallpaper");
        cancellationToken.ThrowIfCancellationRequested();
        // Verify the COM state directly after the COM mutation. The shell's read-only BackgroundType marker can
        // lag the native operation briefly and is used for observation/Spotlight detection, not write confirmation.
        var after = ReadMode(desktop);
        if (!after.CanManage)
            throw new WallpaperException(
                $"Windows accepted the explicit wallpaper request but did not enter a manageable static Picture state; {after.Description}.");
        var read = desktop.GetWallpaper(monitorId, out var pointer);
        var confirmed = TakeString(read, pointer, "GetWallpaper");
        if (!string.Equals(confirmed, requestedPath, StringComparison.OrdinalIgnoreCase))
            throw new WallpaperException("Windows did not confirm the requested wallpaper on the selected display.");
        return new(performed, after);
    }

    internal enum WallpaperNativeState
    {
        StaticPicture, Slideshow, Spotlight, SolidColor, Span, Disabled, RemoteSession, Unsupported
    }
    internal sealed record WallpaperMode(WallpaperNativeState State, WallpaperDesktopState DesktopState,
        string Description, bool CanManage, string? Warning);
    internal sealed record WallpaperMutationResult(bool Performed, WallpaperMode ResultMode);

    internal static WallpaperMode ReadMode(IDesktopWallpaperApi api, int? backgroundType = null)
    {
        Check(api.GetPosition(out var position), "GetPosition");
        Check(api.GetStatus(out var status), "GetStatus");
        Check(api.GetBackgroundColor(out var color), "GetBackgroundColor");
        var state = (status & 4) != 0 ? WallpaperNativeState.RemoteSession
            : !Enum.IsDefined(position) ? WallpaperNativeState.Unsupported
            : position == WallpaperPosition.Span ? WallpaperNativeState.Span
            : backgroundType == 3 ? WallpaperNativeState.Spotlight
            : backgroundType == 2 ? WallpaperNativeState.Slideshow
            : backgroundType == 1 ? WallpaperNativeState.SolidColor
            : backgroundType is not null and not 0 ? WallpaperNativeState.Unsupported
            : (status & 2) != 0 ? WallpaperNativeState.Slideshow
            : (status & 1) == 0 ? WallpaperNativeState.Disabled
            : WallpaperNativeState.StaticPicture;
        var desktopState = state switch
        {
            WallpaperNativeState.StaticPicture => WallpaperDesktopState.Picture,
            WallpaperNativeState.Slideshow => WallpaperDesktopState.Slideshow,
            WallpaperNativeState.Spotlight => WallpaperDesktopState.Spotlight,
            WallpaperNativeState.SolidColor => WallpaperDesktopState.SolidColor,
            WallpaperNativeState.Span => WallpaperDesktopState.Span,
            WallpaperNativeState.Disabled => WallpaperDesktopState.Disabled,
            WallpaperNativeState.RemoteSession => WallpaperDesktopState.RemoteSession,
            _ => WallpaperDesktopState.Unknown
        };
        var kind = backgroundType switch { 0 => "Picture", 1 => "SolidColor", 2 => "Slideshow", 3 => "Spotlight", null => "Unavailable", _ => "Unknown(" + backgroundType + ")" };
        var description = $"state={state}; shell background kind={kind}; position={position}; slideshow flags=0x{status:X}; background COLORREF=0x{color:X6}";
        return new(state, desktopState, description, state == WallpaperNativeState.StaticPicture,
            state == WallpaperNativeState.StaticPicture ? null
                : $"Wallpaper is managed externally: detected {description}. Passive DisplayCore activity will not change this state.");
    }

    private WallpaperMonitorEnumeration ReadMonitors(IDesktopWallpaperApi api, CancellationToken cancellationToken)
    {
        Check(api.GetMonitorDevicePathCount(out var count), "GetMonitorDevicePathCount");
        if (count > 128) throw new WallpaperException("Wallpaper API returned an unreasonable monitor count.");
        var monitors = new List<WallpaperMonitor>();
        var transientEntries = 0;
        for (uint i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var idResult = api.GetMonitorDevicePathAt(i, out var pointer);
            string id;
            try { id = TakeString(idResult, pointer, "GetMonitorDevicePathAt"); }
            catch (WallpaperException exception)
            {
                transientEntries++;
                _logger.LogDebug(exception,
                    "Native wallpaper monitor entry {MonitorIndex} is temporarily unavailable.", i);
                continue;
            }
            if (string.IsNullOrWhiteSpace(id))
            {
                transientEntries++;
                _logger.LogDebug("Native wallpaper monitor entry {MonitorIndex} temporarily returned an empty ID.", i);
                continue;
            }
            var rectResult = api.GetMonitorRECT(id, out var rect);
            var attached = rectResult == 0 && rect.Right > rect.Left && rect.Bottom > rect.Top;
            if (!attached) { monitors.Add(new(id, null, false, WallpaperReadState.Unmapped, null, "Detached or inaccessible wallpaper monitor.")); continue; }
            var device = WindowsIdentityEvidenceReader.Read(id, false).Evidence.DeviceInstanceId;
            var read = api.GetWallpaper(id, out pointer);
            try
            {
                var wallpaper = TakeString(read, pointer, "GetWallpaper");
                monitors.Add(new(id, device, true, string.IsNullOrWhiteSpace(wallpaper) ? WallpaperReadState.NoImage : WallpaperReadState.Image,
                    string.IsNullOrWhiteSpace(wallpaper) ? null : wallpaper, null));
            }
            catch (WallpaperException exception) { monitors.Add(new(id, device, true, WallpaperReadState.Unavailable, null, exception.Message)); }
        }
        _logger.LogDebug(
            "Native wallpaper monitor enumeration completed: reported={ReportedCount}; usable={UsableCount}; transient={TransientCount}.",
            count, monitors.Count, transientEntries);
        return new(monitors, transientEntries);
    }

    private sealed record WallpaperMonitorEnumeration(IReadOnlyList<WallpaperMonitor> Monitors, int TransientEntries);

    private static string SafeFileName(string path) => Path.GetFileName(path);
    private static WallpaperModeException ModeUnavailable(WallpaperMode mode) =>
        new(mode.DesktopState, mode.Warning ?? $"Windows wallpaper state {mode.State} is not available for explicit apply.");

    private static string TakeString(int result, nint pointer, string operation)
    {
        try { Check(result, operation); return Marshal.PtrToStringUni(pointer) ?? ""; }
        finally { if (pointer != 0) Marshal.FreeCoTaskMem(pointer); }
    }
    private static void Check(int result, string operation)
    {
        if (result != 0) throw new WallpaperException($"IDesktopWallpaper.{operation} failed (HRESULT 0x{result:X8}).", Marshal.GetExceptionForHR(result));
    }
}
