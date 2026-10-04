using DisplayCore.Application.Presentation;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Displays;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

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

public enum AdvancedColorMode
{
    Unknown,
    Sdr,
    WideColorGamut,
    Hdr
}

public sealed record AdvancedColorCapability(
    bool IsKnown,
    bool? HdrSupported,
    bool? HdrEnabled,
    bool WideColorSupported,
    bool? WideColorEnabled,
    AdvancedColorMode ActiveMode,
    uint? SdrWhiteLevelNits,
    uint? BitsPerColorChannel,
    string? ColorEncoding,
    string? ColorSpace,
    bool CanSetHdr,
    string? RouteToken = null,
    string? UnavailableReason = null)
{
    public static AdvancedColorCapability Unknown(string? reason = null) =>
        new(false, null, null, false, null, AdvancedColorMode.Unknown,
            null, null, null, null, false, UnavailableReason: reason);
}

public interface IAdvancedColorService
{
    Task<AdvancedColorCapability> GetAsync(DisplayIdentity displayId,
        CancellationToken cancellationToken = default);
}

public enum DisplayColorProfileKind { Unknown, Standard, Extended }
public enum DisplayColorProfileScope { Unknown, System, CurrentUser }
public sealed record DisplayColorProfile(string Identifier, string DisplayName,
    DisplayColorProfileKind Kind);
public sealed record ColorProfileCapability(
    bool IsSupported,
    IReadOnlyList<DisplayColorProfile> AssociatedProfiles,
    string? DefaultStandardProfile,
    string? DefaultExtendedProfile,
    DisplayColorProfileScope Scope,
    bool CanSetDefault,
    string? RouteToken = null,
    string? UnavailableReason = null)
{
    public static ColorProfileCapability Unsupported(string? reason = null) =>
        new(false, [], null, null, DisplayColorProfileScope.Unknown, false,
            UnavailableReason: reason);
}
public interface IColorProfileService
{
    Task<ColorProfileCapability> GetAsync(DisplayIdentity displayId,
        CancellationToken cancellationToken = default);
}

public enum BrightnessCapabilityState { Unsupported, Ambiguous, Supported }
public enum BrightnessBackend { None, IntegratedWmi, ExternalDdcCi }
public sealed record BrightnessCapability(
    BrightnessCapabilityState State,
    BrightnessBackend Backend,
    uint? CurrentPercent = null,
    uint Minimum = 0,
    uint Maximum = 100,
    IReadOnlyList<byte>? SupportedLevels = null,
    bool CanWrite = false,
    string? RouteToken = null,
    string? UnavailableReason = null)
{
    public IReadOnlyList<byte> Levels => SupportedLevels ?? [];
    public static BrightnessCapability Unsupported(string? reason = null) =>
        new(BrightnessCapabilityState.Unsupported, BrightnessBackend.None,
            UnavailableReason: reason);
}
public sealed record BrightnessSetResult(bool Succeeded, bool Verified,
    bool RestorationAttempted, bool RestorationVerified, uint? ObservedPercent,
    string? Error = null);
public interface IDisplayBrightnessService
{
    Task<BrightnessCapability> GetAsync(DisplayIdentity displayId,
        CancellationToken cancellationToken = default);
    Task<BrightnessSetResult> SetAsync(DisplayIdentity displayId, uint percent,
        CancellationToken cancellationToken = default);
}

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
    WindowsScaleCapability? Scale = null,
    AdvancedColorCapability? AdvancedColor = null,
    ColorProfileCapability? ColorProfiles = null,
    BrightnessCapability? Brightness = null);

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
    Task<DisplaySettingsApplyResult> RevertAsync(DisplaySettingsCandidate candidate,
        CancellationToken cancellationToken = default);
}

public sealed class DisplaySettingsService(
    IDisplayProvider displays,
    IDisplayModeCatalog modes,
    IDisplayAdvancedInfoProvider advanced,
    IWindowsScaleService? scale = null,
    IAdvancedColorService? advancedColor = null,
    IColorProfileService? colorProfiles = null,
    IDisplayBrightnessService? brightness = null) : IDisplaySettingsService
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
        var colorCapability = advancedColor is null
            ? AdvancedColorCapability.Unknown("Advanced Color integration is unavailable.")
            : await advancedColor.GetAsync(displayId, cancellationToken);
        var profileCapability = colorProfiles is null
            ? ColorProfileCapability.Unsupported("Color-profile integration is unavailable.")
            : await colorProfiles.GetAsync(displayId, cancellationToken);
        var brightnessCapability = brightness is null
            ? BrightnessCapability.Unsupported("Brightness integration is unavailable.")
            : await brightness.GetAsync(displayId, cancellationToken);
        var current = selected.Display;
        return new(displayId, current.Resolution, current.RefreshRate, current.Orientation,
            modeCatalog, information, baseline, scaleCapability, colorCapability,
            profileCapability, brightnessCapability);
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
    IWindowsScaleService? scale = null,
    ILogger<DisplaySettingsTransactionService>? logger = null) : IDisplaySettingsTransactionService
{
    private readonly ILogger<DisplaySettingsTransactionService> _logger = logger
        ?? NullLogger<DisplaySettingsTransactionService>.Instance;

    public async Task<DisplaySettingsApplyResult> ApplyAsync(DisplaySettingsCandidate candidate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.ScaleIsDirty)
        {
            var scaleOptions = candidate.SupportedScalePercents.ToArray();
            var recommendedIndex = Array.IndexOf(scaleOptions,
                candidate.RecommendedScalePercent ?? 0);
            var currentIndex = Array.IndexOf(scaleOptions,
                candidate.BaselineScalePercent ?? 0);
            var requestedIndex = Array.IndexOf(scaleOptions, candidate.ScalePercent ?? 0);
            _logger.LogInformation(
                "SCALE candidate display={DisplayId}; current={CurrentPercent}; requested={RequestedPercent}; recommended={RecommendedPercent}; currentRelative={CurrentRelative}; requestedRelative={RequestedRelative}.",
                candidate.DisplayId, candidate.BaselineScalePercent, candidate.ScalePercent,
                candidate.RecommendedScalePercent, currentIndex - recommendedIndex,
                requestedIndex - recommendedIndex);
        }
        if (candidate.ModeIsDirty)
        {
            var freshModes = await modes.GetModesAsync(candidate.DisplayId, cancellationToken);
            if (!candidate.IsSupportedBy(freshModes))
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
            {
                _logger.LogWarning(
                    "SCALE preflight display={DisplayId}; capability={Capability}; routeStatus=stale-or-unsupported.",
                    candidate.DisplayId, freshScale.IsSupported ? "supported" : "unsupported");
                return new(new(ProfileApplyStatus.FailedBeforeMutation,
                    ["No native mutation was attempted by DisplayCore.",
                        "The display topology, source route, or Windows scale changed while it was being edited."]));
            }
            _logger.LogInformation(
                "SCALE preflight display={DisplayId}; capability=supported; routeStatus=resolved; fingerprintStatus=matched.",
                candidate.DisplayId);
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
                var rollback = await layouts.ApplyAsync(candidate.CreateRevertRequest(), cancellationToken);
                return new(new(rollback.Succeeded ? ProfileApplyStatus.RolledBack
                        : ProfileApplyStatus.RollbackFailed,
                    ["The display source route changed after the display mode was applied.",
                        .. rollback.ApplyResult.Diagnostics.Select(item => "Display-mode rollback: " + item)],
                    NativeMutationAttempted: true, RollbackAttempted: true,
                    RollbackSucceeded: rollback.Succeeded, FinalTopologyVerified: rollback.Succeeded));
            }
        }

        _logger.LogInformation("SCALE apply display={DisplayId}; requested={RequestedPercent}.",
            candidate.DisplayId, candidate.ScalePercent);
        var scaleResult = await scale!.SetAsync(candidate.DisplayId, freshScale!.RouteToken!,
            candidate.ScalePercent!.Value, cancellationToken);
        if (scaleResult.Succeeded)
        {
            _logger.LogInformation(
                "SCALE verify display={DisplayId}; requested={RequestedPercent}; success=true.",
                candidate.DisplayId, candidate.ScalePercent);
            var diagnostics = (modeResult?.ApplyResult.Diagnostics ?? [])
                .Concat(scaleResult.Diagnostics).ToArray();
            return new(new(ProfileApplyStatus.Applied, diagnostics,
                NativeMutationAttempted: true, FinalTopologyVerified: true));
        }

        var diagnosticsOnFailure = scaleResult.Diagnostics.ToList();
        _logger.LogWarning(
            "SCALE verify display={DisplayId}; requested={RequestedPercent}; success=false; diagnostics={Diagnostics}.",
            candidate.DisplayId, candidate.ScalePercent, string.Join(" | ", scaleResult.Diagnostics));
        var rollbackCapability = await scale.GetAsync(candidate.DisplayId, cancellationToken);
        var scaleRollback = rollbackCapability.IsSupported
            && string.Equals(rollbackCapability.SourceRouteToken, candidate.ScaleSourceRouteToken,
                StringComparison.Ordinal)
            ? await scale.SetAsync(candidate.DisplayId, rollbackCapability.RouteToken!,
                candidate.BaselineScalePercent!.Value, cancellationToken)
            : new WindowsScaleSetResult(false, false, false,
                ["The display source route changed before scale rollback."]);
        _logger.Log(scaleRollback.Succeeded ? LogLevel.Information : LogLevel.Warning,
            "SCALE rollback display={DisplayId}; baseline={BaselinePercent}; success={Succeeded}; diagnostics={Diagnostics}.",
            candidate.DisplayId, candidate.BaselineScalePercent, scaleRollback.Succeeded,
            string.Join(" | ", scaleRollback.Diagnostics));
        diagnosticsOnFailure.AddRange(scaleRollback.Diagnostics.Select(item => "Scale rollback: " + item));
        var modeRollbackSucceeded = true;
        if (modeResult is not null)
        {
            var modeRollback = await layouts.ApplyAsync(candidate.CreateRevertRequest(), cancellationToken);
            modeRollbackSucceeded = modeRollback.Succeeded;
            diagnosticsOnFailure.AddRange(modeRollback.ApplyResult.Diagnostics
                .Select(item => "Display-mode rollback: " + item));
        }
        var rollbackSucceeded = scaleRollback.Succeeded && modeRollbackSucceeded;
        return new(new(rollbackSucceeded ? ProfileApplyStatus.RolledBack : ProfileApplyStatus.RollbackFailed,
            diagnosticsOnFailure, NativeMutationAttempted: true, RollbackAttempted: true,
            RollbackSucceeded: rollbackSucceeded, FinalTopologyVerified: rollbackSucceeded));
    }

    public async Task<DisplaySettingsApplyResult> RevertAsync(DisplaySettingsCandidate candidate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var diagnostics = new List<string>();
        var scaleSucceeded = true;
        var scaleAttempted = false;
        if (candidate.ScaleIsDirty)
        {
            scaleAttempted = true;
            var capability = scale is null
                ? WindowsScaleCapability.Unsupported("Windows scale integration is unavailable.")
                : await scale.GetAsync(candidate.DisplayId, cancellationToken);
            if (!capability.IsSupported
                || capability.RouteToken is null
                || candidate.BaselineScalePercent is null
                || !string.Equals(capability.SourceRouteToken,
                    candidate.ScaleSourceRouteToken, StringComparison.Ordinal))
            {
                scaleSucceeded = false;
                diagnostics.Add("The display source route changed before scale restoration.");
            }
            else
            {
                var result = await scale!.SetAsync(candidate.DisplayId, capability.RouteToken,
                    candidate.BaselineScalePercent.Value, cancellationToken);
                scaleSucceeded = result.Succeeded;
                diagnostics.AddRange(result.Diagnostics.Select(item => "Scale restoration: " + item));
            }
        }

        DisplayLayoutResult? modeResult = null;
        if (candidate.ModeIsDirty)
        {
            modeResult = await layouts.ApplyAsync(candidate.CreateRevertRequest(), cancellationToken);
            diagnostics.AddRange(modeResult.ApplyResult.Diagnostics
                .Select(item => "Display-mode restoration: " + item));
        }
        var succeeded = scaleSucceeded && (modeResult?.Succeeded ?? true);
        _logger.Log(succeeded ? LogLevel.Information : LogLevel.Warning,
            "Display-settings safety restoration display={DisplayId}; modeAttempted={ModeAttempted}; scaleAttempted={ScaleAttempted}; success={Succeeded}.",
            candidate.DisplayId, candidate.ModeIsDirty, scaleAttempted, succeeded);
        return new(new(succeeded ? ProfileApplyStatus.Applied : ProfileApplyStatus.RollbackFailed,
            diagnostics, NativeMutationAttempted: scaleAttempted
                || modeResult?.ApplyResult.NativeMutationAttempted == true,
            RollbackAttempted: true, RollbackSucceeded: succeeded,
            FinalTopologyVerified: succeeded));
    }
}
