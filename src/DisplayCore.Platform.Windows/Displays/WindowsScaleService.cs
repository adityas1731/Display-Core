using System.Runtime.InteropServices;
using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DisplayCore.Platform.Windows.Displays;

internal sealed record WindowsScaleNativeProbe(
    string RouteToken,
    int MinimumRelativeStep,
    int CurrentRelativeStep,
    int MaximumRelativeStep);

internal interface IWindowsScaleBackend
{
    WindowsScaleNativeProbe? Probe(DisplayConnectionEvidence? connection);
    int Set(DisplayConnectionEvidence? connection, string expectedRouteToken, int relativeStep);
}

public sealed class WindowsScaleService : IWindowsScaleService
{
    private static readonly uint[] ScaleSteps =
        [100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500];
    private readonly IDisplayProvider _displays;
    private readonly IWindowsScaleBackend _backend;
    private readonly ILogger<WindowsScaleService> _logger;

    public WindowsScaleService(IDisplayProvider displays,
        ILogger<WindowsScaleService>? logger = null) : this(displays, new WindowsScaleBackend(), logger) { }

    internal WindowsScaleService(IDisplayProvider displays, IWindowsScaleBackend backend,
        ILogger<WindowsScaleService>? logger = null)
    {
        _displays = displays;
        _backend = backend;
        _logger = logger ?? NullLogger<WindowsScaleService>.Instance;
    }

    public async Task<WindowsScaleCapability> GetAsync(DisplayIdentity displayId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var resolved = await ResolveAsync(displayId, cancellationToken);
            var probe = _backend.Probe(resolved.Entry.ConnectionEvidence);
            var capability = Map(probe, resolved.TopologyToken);
            _logger.Log(capability.IsSupported ? LogLevel.Information : LogLevel.Warning,
                "SCALE capability display={DisplayId}; result={Result}; current={CurrentPercent}; recommended={RecommendedPercent}; minimum={MinimumPercent}; maximum={MaximumPercent}; routeStatus={RouteStatus}.",
                displayId, capability.IsSupported ? "supported" : "unsupported",
                capability.CurrentPercent, capability.RecommendedPercent,
                capability.Options.FirstOrDefault(), capability.Options.LastOrDefault(),
                probe is null ? "unresolved" : "resolved");
            return capability;
        }
        catch (Exception exception) when (exception is DisplayDiscoveryException
            or ExternalException or InvalidOperationException)
        {
            _logger.LogWarning(exception,
                "SCALE capability display={DisplayId}; result=unsupported; routeStatus=unresolved.",
                displayId);
            return WindowsScaleCapability.Unsupported(exception.Message);
        }
    }

    public async Task<WindowsScaleSetResult> SetAsync(DisplayIdentity displayId,
        string expectedRouteToken, uint requestedPercent,
        CancellationToken cancellationToken = default)
    {
        var mutationAttempted = false;
        try
        {
            var before = await ResolveAsync(displayId, cancellationToken);
            var beforeProbe = _backend.Probe(before.Entry.ConnectionEvidence);
            var capability = Map(beforeProbe, before.TopologyToken);
            if (!capability.IsSupported || beforeProbe is null)
            {
                _logger.LogWarning(
                    "SCALE preflight display={DisplayId}; capability=unsupported; routeStatus=unresolved.",
                    displayId);
                return Failure(false, "Windows scale is unsupported for the current display route.");
            }
            if (!string.Equals(capability.RouteToken, expectedRouteToken, StringComparison.Ordinal))
            {
                _logger.LogWarning(
                    "SCALE preflight display={DisplayId}; capability=supported; routeStatus=stale; fingerprintStatus=mismatch.",
                    displayId);
                return Failure(false, "The display source route changed while Windows scale was being edited.");
            }
            var optionIndex = Array.IndexOf(ScaleSteps, requestedPercent);
            var recommendedIndex = -beforeProbe.MinimumRelativeStep;
            var requestedRelative = optionIndex - recommendedIndex;
            if (optionIndex < 0 || !capability.Options.Contains(requestedPercent)
                || requestedRelative < beforeProbe.MinimumRelativeStep
                || requestedRelative > beforeProbe.MaximumRelativeStep)
                return Failure(false, "The requested Windows scale is no longer supported.");

            mutationAttempted = true;
            _logger.LogInformation(
                "SCALE apply display={DisplayId}; requested={RequestedPercent}; requestedRelative={RequestedRelative}.",
                displayId, requestedPercent, requestedRelative);
            var setResult = _backend.Set(before.Entry.ConnectionEvidence,
                beforeProbe.RouteToken, requestedRelative);
            if (setResult != 0)
            {
                _logger.LogWarning(
                    "SCALE apply display={DisplayId}; requested={RequestedPercent}; setterResult={SetterResult}.",
                    displayId, requestedPercent, setResult);
                return Failure(true, $"Windows rejected the scale change (error {setResult}).");
            }

            var afterResolved = await ResolveAsync(displayId, cancellationToken);
            var afterProbe = _backend.Probe(afterResolved.Entry.ConnectionEvidence);
            var after = Map(afterProbe, afterResolved.TopologyToken);
            if (!after.IsSupported || afterProbe is null
                || !string.Equals(after.SourceRouteToken, beforeProbe.RouteToken,
                    StringComparison.Ordinal)
                || !string.Equals(afterResolved.TopologyToken, before.TopologyToken,
                    StringComparison.Ordinal))
                return Failure(true, "The display source route changed before scale verification.");
            if (after.CurrentPercent != requestedPercent)
            {
                _logger.LogWarning(
                    "SCALE verify display={DisplayId}; requested={RequestedPercent}; observed={ObservedPercent}; success=false.",
                    displayId, requestedPercent, after.CurrentPercent);
                return Failure(true,
                    $"Windows reported {after.CurrentPercent?.ToString() ?? "an unknown value"}% after {requestedPercent}% was requested.");
            }
            _logger.LogInformation(
                "SCALE verify display={DisplayId}; requested={RequestedPercent}; observed={ObservedPercent}; success=true.",
                displayId, requestedPercent, after.CurrentPercent);
            return new(true, true, true,
                [$"Windows scale was set to {requestedPercent}% and verified on the current source route."]);
        }
        catch (Exception exception) when (exception is DisplayDiscoveryException
            or ExternalException or InvalidOperationException)
        {
            _logger.LogWarning(exception,
                "SCALE operation display={DisplayId}; requested={RequestedPercent}; mutationAttempted={MutationAttempted}; success=false.",
                displayId, requestedPercent, mutationAttempted);
            return Failure(mutationAttempted, exception.Message);
        }
    }

    private static WindowsScaleSetResult Failure(bool mutationAttempted, string message) =>
        new(false, mutationAttempted, false, [message]);

    internal static WindowsScaleCapability Map(WindowsScaleNativeProbe? probe,
        string? topologyToken = null)
    {
        if (probe is null) return WindowsScaleCapability.Unsupported();
        if (Marshal.SizeOf<CcdNative.SourceDpiScaleGet>() != 32
            || Marshal.SizeOf<CcdNative.SourceDpiScaleSet>() != 24)
            return WindowsScaleCapability.Unsupported("The Windows DPI packet layout is unexpected.");
        if (probe.MinimumRelativeStep > probe.CurrentRelativeStep
            || probe.CurrentRelativeStep > probe.MaximumRelativeStep)
            return WindowsScaleCapability.Unsupported("Windows returned an invalid DPI scale range.");
        var recommendedIndex = -probe.MinimumRelativeStep;
        var currentIndex = recommendedIndex + probe.CurrentRelativeStep;
        var maximumIndex = recommendedIndex + probe.MaximumRelativeStep;
        if (recommendedIndex < 0 || currentIndex < 0 || maximumIndex < recommendedIndex
            || maximumIndex >= ScaleSteps.Length)
            return WindowsScaleCapability.Unsupported("Windows returned an unmappable DPI scale range.");
        var options = ScaleSteps.Take(maximumIndex + 1).ToArray();
        if (options.Length == 0 || options[0] != 100)
            return WindowsScaleCapability.Unsupported("Windows returned an unexpected minimum DPI scale.");
        var routeToken = topologyToken is null ? probe.RouteToken
            : probe.RouteToken + "||" + topologyToken;
        routeToken += "||dpi=" + probe.CurrentRelativeStep;
        return new(true, ScaleSteps[currentIndex], ScaleSteps[recommendedIndex], options,
            routeToken, probe.RouteToken);
    }

    private async Task<(DisplayEntry Entry, string TopologyToken)> ResolveAsync(
        DisplayIdentity displayId, CancellationToken cancellationToken)
    {
        var snapshot = await _displays.GetDisplaysAsync(cancellationToken);
        var active = snapshot.Displays.Where(entry => entry.Display.IsActive).ToArray();
        var entry = active.SingleOrDefault(candidate => candidate.Identity is
        {
            Id: var id,
            Result: IdentityResult.New or IdentityResult.Matched,
            Confidence: IdentityConfidence.Strong or IdentityConfidence.Exact
        } && id == displayId) ?? throw new DisplayDiscoveryException(
            "The selected display no longer has a unique trusted persistent identity.");
        if (active.Any(candidate => candidate.Identity is not
            {
                Id: not null,
                Result: IdentityResult.New or IdentityResult.Matched,
                Confidence: IdentityConfidence.Strong or IdentityConfidence.Exact
            }))
            throw new DisplayDiscoveryException(
                "An active display no longer has a trusted persistent identity.");
        var token = string.Join(";", active.OrderBy(candidate => candidate.Identity!.Id!.Value.Value)
            .Select(candidate => string.Join("|", candidate.Identity!.Id!.Value,
                DisplayRouteFingerprint.Create(candidate.ConnectionEvidence),
                candidate.Display.Position.X, candidate.Display.Position.Y,
                candidate.Display.Resolution.Width, candidate.Display.Resolution.Height,
                candidate.Display.RefreshRate.Numerator, candidate.Display.RefreshRate.Denominator,
                candidate.Display.Orientation, candidate.Display.IsPrimary)));
        return (entry, token);
    }
}

internal sealed class WindowsScaleBackend : IWindowsScaleBackend
{
    internal const int GetSourceDpiScaleType = -3;
    internal const int SetSourceDpiScaleType = -4;

    public WindowsScaleNativeProbe? Probe(DisplayConnectionEvidence? connection)
    {
        var route = Resolve(connection);
        if (route is null) return null;
        var request = new CcdNative.SourceDpiScaleGet
        {
            Header = CcdNative.CreateHeader<CcdNative.SourceDpiScaleGet>(
                unchecked((uint)GetSourceDpiScaleType), route.Value.Adapter, route.Value.SourceId)
        };
        if (CcdNative.GetSourceDpiScale(ref request) != 0) return null;
        return new(route.Value.Token, request.MinimumRelativeStep,
            request.CurrentRelativeStep, request.MaximumRelativeStep);
    }

    public int Set(DisplayConnectionEvidence? connection, string expectedRouteToken, int relativeStep)
    {
        var route = Resolve(connection);
        if (route is null || !string.Equals(route.Value.Token, expectedRouteToken,
                StringComparison.Ordinal))
            return 1167; // ERROR_DEVICE_NOT_CONNECTED: fail closed before the undocumented setter.
        var request = new CcdNative.SourceDpiScaleSet
        {
            Header = CcdNative.CreateHeader<CcdNative.SourceDpiScaleSet>(
                unchecked((uint)SetSourceDpiScaleType), route.Value.Adapter, route.Value.SourceId),
            RelativeStep = relativeStep
        };
        return CcdNative.SetSourceDpiScale(ref request);
    }

    private static (CcdNative.Luid Adapter, uint SourceId, string Token)? Resolve(
        DisplayConnectionEvidence? connection)
    {
        if (connection?.SourceName is null || connection.SourceAdapterId is null
            || connection.SourceId is null) return null;
        foreach (var path in ActivePaths())
        {
            var source = new CcdNative.SourceName
            {
                Header = CcdNative.CreateHeader<CcdNative.SourceName>(1,
                    path.Source.Adapter, path.Source.Id)
            };
            if (CcdNative.GetSourceName(ref source) != 0
                || !string.Equals(source.Name, connection.SourceName,
                    StringComparison.OrdinalIgnoreCase)
                || !string.Equals(path.Source.Adapter.ToString(), connection.SourceAdapterId,
                    StringComparison.OrdinalIgnoreCase)
                || path.Source.Id != connection.SourceId.Value) continue;
            var token = string.Join("|", path.Source.Adapter, path.Source.Id,
                path.Target.Adapter, path.Target.Id, source.Name);
            return (path.Source.Adapter, path.Source.Id, token);
        }
        return null;
    }

    private static IReadOnlyList<CcdNative.PathInfo> ActivePaths()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var result = CcdNative.GetDisplayConfigBufferSizes(CcdNative.QueryFlags,
                out var pathCount, out var modeCount);
            if (result != 0) throw new ExternalException("Could not size the active display routes.", result);
            var paths = new CcdNative.PathInfo[pathCount];
            var modes = new CcdNative.ModeInfo[modeCount];
            result = CcdNative.QueryDisplayConfig(CcdNative.QueryFlags, ref pathCount,
                paths, ref modeCount, modes, 0);
            if (result == 0) return paths.Take((int)pathCount).ToArray();
            if (result != CcdNative.InsufficientBuffer)
                throw new ExternalException("Could not read the active display routes.", result);
        }
        throw new InvalidOperationException("The active display routes kept changing.");
    }
}
