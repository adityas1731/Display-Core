using DisplayCore.Application.Presentation;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Displays;

namespace DisplayCore.Application.Displays;

public sealed record DisplayModeOption(DisplayResolution Resolution, RefreshRate RefreshRate,
    bool IsPreferred = false);

public sealed record DisplayModeCatalogResult(IReadOnlyList<DisplayModeOption> Modes);

public sealed record DisplayAdvancedInfo(
    uint? ScalePercent = null,
    DisplayResolution? DesktopResolution = null,
    DisplayResolution? ActiveSignalResolution = null,
    uint? BitsPerColorChannel = null,
    string? ColorEncoding = null,
    string? ColorSpace = null,
    string? AdapterName = null,
    string? Connector = null,
    string? DynamicRefreshState = null);

public sealed record WindowsScaleCapability(
    bool IsSupported,
    uint? CurrentPercent = null,
    uint? RecommendedPercent = null,
    IReadOnlyList<uint>? SupportedPercents = null,
    string? RouteToken = null,
    string? SourceRouteToken = null,
    string? UnavailableReason = null)
{
    public IReadOnlyList<uint> Options => SupportedPercents ?? [];
    public static WindowsScaleCapability Unsupported(string? reason = null) =>
        new(false, UnavailableReason: reason);
}

public sealed record WindowsScaleSetResult(
    bool Succeeded,
    bool NativeMutationAttempted,
    bool Verified,
    IReadOnlyList<string> Diagnostics);

public interface IWindowsScaleService
{
    Task<WindowsScaleCapability> GetAsync(DisplayIdentity displayId,
        CancellationToken cancellationToken = default);
    Task<WindowsScaleSetResult> SetAsync(DisplayIdentity displayId, string expectedRouteToken,
        uint requestedPercent, CancellationToken cancellationToken = default);
}

public sealed record DisplaySettingsSnapshot(
    DisplayIdentity DisplayId,
    DisplayResolution Resolution,
    RefreshRate RefreshRate,
    DisplayOrientation Orientation,
    DisplayModeCatalogResult ModeCatalog,
    DisplayAdvancedInfo Advanced,
    IReadOnlyList<DisplayLayoutTarget> BaselineTopology,
    WindowsScaleCapability? Scale = null);

public interface IDisplayModeCatalog
{
    Task<DisplayModeCatalogResult> GetModesAsync(DisplayIdentity displayId,
        CancellationToken cancellationToken = default);
}

public interface IDisplayAdvancedInfoProvider
{
    Task<DisplayAdvancedInfo> GetInfoAsync(DisplayIdentity displayId,
        CancellationToken cancellationToken = default);
}

public interface IDisplaySettingsService
{
    Task<DisplaySettingsSnapshot> GetAsync(DisplayIdentity displayId,
        CancellationToken cancellationToken = default);
}

public sealed record DisplaySettingsApplyResult(ProfileApplyResult ApplyResult)
{
    public bool Succeeded => ApplyResult.Succeeded;
}

public interface IDisplaySettingsTransactionService
{
    Task<DisplaySettingsApplyResult> ApplyAsync(DisplaySettingsCandidate candidate,
        CancellationToken cancellationToken = default);
}

public sealed class DisplaySettingsService(
    IDisplayProvider displays,
    IDisplayModeCatalog modes,
    IDisplayAdvancedInfoProvider advanced,
    IWindowsScaleService? scale = null) : IDisplaySettingsService
{
    public async Task<DisplaySettingsSnapshot> GetAsync(DisplayIdentity displayId,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await displays.GetDisplaysAsync(cancellationToken);
        var active = snapshot.Displays.Where(entry => entry.Display.IsActive).ToArray();
        var selected = active.SingleOrDefault(entry => entry.Identity is
        {
            Id: var id,
            Result: IdentityResult.New or IdentityResult.Matched,
            Confidence: IdentityConfidence.Strong or IdentityConfidence.Exact
        } && id == displayId) ?? throw new DisplayDiscoveryException(
            "The selected display no longer has a unique trusted persistent identity.");
        var baseline = active.Select(entry =>
        {
            if (entry.Identity is not
                {
                    Id: { } id,
                    Result: IdentityResult.New or IdentityResult.Matched,
                    Confidence: IdentityConfidence.Strong or IdentityConfidence.Exact
                })
                throw new DisplayDiscoveryException(
                    $"Active display '{entry.Display.Name}' does not have a trusted persistent identity.");
            var display = entry.Display;
            return new DisplayLayoutTarget(id, display.IsPrimary, display.IsPrimary,
                display.Position, display.Position, display.Resolution, display.RefreshRate,
                display.Orientation)
            {
                RouteFingerprint = DisplayRouteFingerprint.Create(entry.ConnectionEvidence)
            };
        }).ToArray();
        var modeCatalog = await modes.GetModesAsync(displayId, cancellationToken);
        var information = await advanced.GetInfoAsync(displayId, cancellationToken);
        var scaleCapability = scale is null
            ? WindowsScaleCapability.Unsupported("Experimental Windows scale integration is unavailable.")
            : await scale.GetAsync(displayId, cancellationToken);
        var current = selected.Display;
        return new(displayId, current.Resolution, current.RefreshRate, current.Orientation,
            modeCatalog, information, baseline, scaleCapability);
    }
}

public static class DisplayRouteFingerprint
{
    public static string? Create(DisplayConnectionEvidence? connection)
    {
        if (connection is null) return null;
        return string.Join("|", connection.SourceAdapterId, connection.SourceId,
            connection.AdapterId, connection.TargetId, connection.SourceName,
            connection.ConnectorInstance, connection.MonitorDevicePath);
    }
}

public sealed class DisplaySettingsTransactionService(
    IDisplayModeCatalog modes,
    IDisplayLayoutService layouts,
    IWindowsScaleService? scale = null) : IDisplaySettingsTransactionService
{
    public async Task<DisplaySettingsApplyResult> ApplyAsync(DisplaySettingsCandidate candidate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.ModeIsDirty)
        {
            var freshModes = await modes.GetModesAsync(candidate.DisplayId, cancellationToken);
            if (!freshModes.Modes.Any(mode => mode.Resolution == candidate.Resolution
                    && mode.RefreshRate == candidate.RefreshRate))
                return new(new(ProfileApplyStatus.FailedBeforeMutation,
                    ["No native mutation was attempted by DisplayCore.",
                        "The selected resolution and refresh-rate combination is no longer supported."]));
        }
        if (candidate.ScaleIsDirty && (scale is null || candidate.ScaleRouteToken is null
                || candidate.ScaleSourceRouteToken is null
                || candidate.ScalePercent is null || candidate.BaselineScalePercent is null))
            return new(new(ProfileApplyStatus.FailedBeforeMutation,
                ["No native mutation was attempted by DisplayCore.",
                    "Windows scale is no longer available for this display route."]));

        WindowsScaleCapability? freshScale = null;
        if (candidate.ScaleIsDirty)
        {
            freshScale = await scale!.GetAsync(candidate.DisplayId, cancellationToken);
            if (!freshScale.IsSupported
                || !string.Equals(freshScale.RouteToken, candidate.ScaleRouteToken,
                    StringComparison.Ordinal)
                || !freshScale.Options.Contains(candidate.ScalePercent!.Value))
                return new(new(ProfileApplyStatus.FailedBeforeMutation,
                    ["No native mutation was attempted by DisplayCore.",
                        "The display topology, source route, or Windows scale changed while it was being edited."]));
        }

        DisplayLayoutResult? modeResult = null;
        if (candidate.ModeIsDirty)
        {
            modeResult = await layouts.ApplyAsync(candidate.CreateRequest(), cancellationToken);
            if (!modeResult.Succeeded) return new(modeResult.ApplyResult);
        }
        if (!candidate.ScaleIsDirty)
            return modeResult is not null ? new(modeResult.ApplyResult)
                : new(new(ProfileApplyStatus.Applied, ["No display setting changed."],
                    FinalTopologyVerified: true));

        if (candidate.ModeIsDirty)
        {
            freshScale = await scale!.GetAsync(candidate.DisplayId, cancellationToken);
            if (!freshScale.IsSupported
                || !string.Equals(freshScale.SourceRouteToken, candidate.ScaleSourceRouteToken,
                    StringComparison.Ordinal)
                || !freshScale.Options.Contains(candidate.ScalePercent!.Value))
            {
                var rollback = await layouts.ApplyAsync(candidate.CreateBaselineRequest(), cancellationToken);
                return new(new(rollback.Succeeded ? ProfileApplyStatus.RolledBack
                        : ProfileApplyStatus.RollbackFailed,
                    ["The display source route changed after the display mode was applied.",
                        .. rollback.ApplyResult.Diagnostics.Select(item => "Display-mode rollback: " + item)],
                    NativeMutationAttempted: true, RollbackAttempted: true,
                    RollbackSucceeded: rollback.Succeeded, FinalTopologyVerified: rollback.Succeeded));
            }
        }

        var scaleResult = await scale!.SetAsync(candidate.DisplayId, freshScale!.RouteToken!,
            candidate.ScalePercent!.Value, cancellationToken);
        if (scaleResult.Succeeded)
        {
            var diagnostics = (modeResult?.ApplyResult.Diagnostics ?? [])
                .Concat(scaleResult.Diagnostics).ToArray();
            return new(new(ProfileApplyStatus.Applied, diagnostics,
                NativeMutationAttempted: true, FinalTopologyVerified: true));
        }

        var diagnosticsOnFailure = scaleResult.Diagnostics.ToList();
        var rollbackCapability = await scale.GetAsync(candidate.DisplayId, cancellationToken);
        var scaleRollback = rollbackCapability.IsSupported
            && string.Equals(rollbackCapability.SourceRouteToken, candidate.ScaleSourceRouteToken,
                StringComparison.Ordinal)
            ? await scale.SetAsync(candidate.DisplayId, rollbackCapability.RouteToken!,
                candidate.BaselineScalePercent!.Value, cancellationToken)
            : new WindowsScaleSetResult(false, false, false,
                ["The display source route changed before scale rollback."]);
        diagnosticsOnFailure.AddRange(scaleRollback.Diagnostics.Select(item => "Scale rollback: " + item));
        var modeRollbackSucceeded = true;
        if (modeResult is not null)
        {
            var modeRollback = await layouts.ApplyAsync(candidate.CreateBaselineRequest(), cancellationToken);
            modeRollbackSucceeded = modeRollback.Succeeded;
            diagnosticsOnFailure.AddRange(modeRollback.ApplyResult.Diagnostics
                .Select(item => "Display-mode rollback: " + item));
        }
        var rollbackSucceeded = scaleRollback.Succeeded && modeRollbackSucceeded;
        return new(new(rollbackSucceeded ? ProfileApplyStatus.RolledBack : ProfileApplyStatus.RollbackFailed,
            diagnosticsOnFailure, NativeMutationAttempted: true, RollbackAttempted: true,
            RollbackSucceeded: rollbackSucceeded, FinalTopologyVerified: rollbackSucceeded));
    }
}
