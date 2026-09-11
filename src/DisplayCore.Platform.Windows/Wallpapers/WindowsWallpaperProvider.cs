using System.Runtime.InteropServices;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Core.Displays;
using DisplayCore.Platform.Windows.Displays;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Platform.Windows.Wallpapers;

public sealed class WindowsWallpaperProvider(ILogger<WindowsWallpaperProvider>? logger = null) : IWallpaperProvider
{
    private readonly ILogger<WindowsWallpaperProvider> _logger = FailureIsolatedLogger.Wrap(logger);

    public bool FileExists(string path) => File.Exists(path);

    public Task<WallpaperInspection> InspectAsync(IReadOnlyList<DisplayEntry> displays, CancellationToken cancellationToken = default)
        => WallpaperSta.RunAsync(() => WallpaperSta.WithDesktop(api =>
        {
            var (position, canManage, warning) = ReadMode(api);
            var enumeration = ReadMonitors(api, cancellationToken);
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
            return new WallpaperInspection(observations, position, canManage, warning);
        }), cancellationToken);

    public async Task ApplyAsync(DisplayEntry display, string path, CancellationToken cancellationToken = default)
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
            var (_, canManage, warning) = ReadMode(api);
            if (!canManage) throw new WallpaperException(warning!);
            var enumeration = ReadMonitors(api, cancellationToken);
            var mapping = WallpaperMonitorMapper.Map(candidates[0], fresh.Displays, enumeration.Monitors,
                enumeration.TransientEntries > 0);
            if (mapping.Monitor is not { State: WallpaperReadState.Image or WallpaperReadState.NoImage } monitor)
                throw mapping.IsTransient
                    ? new WallpaperTransientException("Wallpaper monitor mapping is temporarily unavailable while Windows reconnects displays.")
                    : new WallpaperException("Restore cancelled: " + mapping.Evidence);
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.Equals(monitor.Path, path, StringComparison.OrdinalIgnoreCase))
                Check(api.SetWallpaper(monitor.Id, path), "SetWallpaper");
            cancellationToken.ThrowIfCancellationRequested();
            var read = api.GetWallpaper(monitor.Id, out var pointer);
            var confirmed = TakeString(read, pointer, "GetWallpaper");
            if (!string.Equals(confirmed, path, StringComparison.OrdinalIgnoreCase))
                throw new WallpaperException("Windows did not confirm the requested wallpaper on the selected display.");
            return true;
        }), cancellationToken);
    }

    private static (string Position, bool CanManage, string? Warning) ReadMode(IDesktopWallpaper api)
    {
        Check(api.GetPosition(out var position), "GetPosition");
        Check(api.GetStatus(out var status), "GetStatus");
        Check(api.GetBackgroundColor(out var color), "GetBackgroundColor");
        var supported = Enum.IsDefined(position) && position != WallpaperPosition.Span && (status & 1) != 0 && (status & 6) == 0;
        return ($"{position}; slideshow flags=0x{status:X}; background COLORREF=0x{color:X6}", supported,
            supported ? null : "Wallpaper capture/restore paused: Span, slideshow, disabled background or remote-session state is not managed by T005.");
    }

    private WallpaperMonitorEnumeration ReadMonitors(IDesktopWallpaper api, CancellationToken cancellationToken)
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
