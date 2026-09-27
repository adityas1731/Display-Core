using System.Runtime.InteropServices;
using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DisplayCore.Platform.Windows.Displays;

internal sealed record WindowsAdvancedColorProbe(
    bool SplitApiAvailable,
    uint Flags,
    uint ColorEncoding,
    uint BitsPerColorChannel,
    uint? ActiveColorMode,
    uint? SdrWhiteLevel,
    string RouteToken);

internal interface IWindowsAdvancedColorBackend
{
    WindowsAdvancedColorProbe? Probe(DisplayConnectionEvidence? connection);
}

public sealed class WindowsAdvancedColorService : IAdvancedColorService
{
    private readonly IDisplayProvider _displays;
    private readonly IWindowsAdvancedColorBackend _backend;
    private readonly ILogger<WindowsAdvancedColorService> _logger;

    public WindowsAdvancedColorService(IDisplayProvider displays,
        ILogger<WindowsAdvancedColorService>? logger = null)
        : this(displays, new WindowsAdvancedColorBackend(), logger) { }

    internal WindowsAdvancedColorService(IDisplayProvider displays,
        IWindowsAdvancedColorBackend backend,
        ILogger<WindowsAdvancedColorService>? logger = null)
    {
        _displays = displays;
        _backend = backend;
        _logger = logger ?? NullLogger<WindowsAdvancedColorService>.Instance;
    }

    public async Task<AdvancedColorCapability> GetAsync(DisplayIdentity displayId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var snapshot = await _displays.GetDisplaysAsync(cancellationToken);
            var entry = snapshot.Displays.SingleOrDefault(candidate => candidate.Display.IsActive
                && candidate.Identity is
                {
                    Id: var id,
                    Result: IdentityResult.New or IdentityResult.Matched,
                    Confidence: IdentityConfidence.Strong or IdentityConfidence.Exact
                } && id == displayId) ?? throw new DisplayDiscoveryException(
                    "The selected display no longer has a unique trusted persistent identity.");
            var capability = Map(_backend.Probe(entry.ConnectionEvidence));
            _logger.Log(capability.IsKnown ? LogLevel.Information : LogLevel.Warning,
                "HDR capability display={DisplayId}; splitApi={SplitApi}; supported={Supported}; current={Current}; activeMode={ActiveMode}; routeStatus={RouteStatus}; editable={Editable}.",
                displayId, capability.HdrSupported is not null, capability.HdrSupported,
                capability.HdrEnabled, capability.ActiveMode,
                capability.RouteToken is null ? "unresolved" : "resolved", capability.CanSetHdr);
            return capability;
        }
        catch (Exception exception) when (exception is DisplayDiscoveryException
            or ExternalException or InvalidOperationException)
        {
            _logger.LogWarning(exception,
                "HDR capability display={DisplayId}; result=unknown; routeStatus=unresolved.", displayId);
            return AdvancedColorCapability.Unknown(exception.Message);
        }
    }

    internal static AdvancedColorCapability Map(WindowsAdvancedColorProbe? probe)
    {
        if (probe is null) return AdvancedColorCapability.Unknown();
        var encoding = probe.ColorEncoding switch
        {
            0 => "RGB",
            1 => "YCbCr 4:4:4",
            2 => "YCbCr 4:2:2",
            3 => "YCbCr 4:2:0",
            4 => "Intensity",
            _ => null
        };
        var whiteNits = probe.SdrWhiteLevel is { } raw
            ? (uint?)Math.Round(raw / 1000d * 80d, MidpointRounding.AwayFromZero)
            : null;
        if (!probe.SplitApiAvailable)
        {
            var advancedSupported = (probe.Flags & 1) != 0;
            var advancedEnabled = (probe.Flags & 2) != 0;
            var wideEnforced = (probe.Flags & 4) != 0;
            return new(true, null, null, advancedSupported,
                advancedEnabled || wideEnforced,
                wideEnforced ? AdvancedColorMode.WideColorGamut : AdvancedColorMode.Unknown,
                whiteNits, probe.BitsPerColorChannel, encoding, null, false,
                probe.RouteToken,
                "This Windows runtime does not distinguish HDR from other Advanced Color modes.");
        }

        var hdrSupported = (probe.Flags & (1u << 4)) != 0;
        var hdrEnabled = (probe.Flags & (1u << 5)) != 0;
        var wcgSupported = (probe.Flags & (1u << 6)) != 0;
        var wcgEnabled = (probe.Flags & (1u << 7)) != 0;
        var mode = probe.ActiveColorMode switch
        {
            0 => AdvancedColorMode.Sdr,
            1 => AdvancedColorMode.WideColorGamut,
            2 => AdvancedColorMode.Hdr,
            _ => AdvancedColorMode.Unknown
        };
        var colorSpace = mode switch
        {
            AdvancedColorMode.Sdr => "SDR / sRGB",
            AdvancedColorMode.WideColorGamut => "WCG / scRGB",
            AdvancedColorMode.Hdr => "HDR / scRGB",
            _ => null
        };
        // Mutation remains deliberately disabled until SET_HDR_STATE is proven to mutate and
        // restore successfully in the interactive app context on real HDR-capable hardware.
        return new(true, hdrSupported, hdrEnabled, wcgSupported, wcgEnabled, mode,
            whiteNits, probe.BitsPerColorChannel, encoding, colorSpace, false,
            probe.RouteToken,
            hdrSupported ? "HDR control has not passed the required physical mutation proof."
                : null);
    }
}

internal sealed class WindowsAdvancedColorBackend : IWindowsAdvancedColorBackend
{
    private const uint GetAdvancedColorInfo = 9;
    private const uint GetSdrWhiteLevel = 11;
    private const uint GetAdvancedColorInfo2 = 15;

    public WindowsAdvancedColorProbe? Probe(DisplayConnectionEvidence? connection)
    {
        var route = Resolve(connection);
        if (route is null) return null;
        uint? white = null;
        var whiteRequest = new CcdNative.SdrWhiteLevel
        {
            Header = CcdNative.CreateHeader<CcdNative.SdrWhiteLevel>(GetSdrWhiteLevel,
                route.Value.Adapter, route.Value.TargetId)
        };
        if (CcdNative.GetSdrWhiteLevel(ref whiteRequest) == 0) white = whiteRequest.Value;

        if (Environment.OSVersion.Version.Build >= 22000)
        {
            var request = new CcdNative.AdvancedColorInfo2
            {
                Header = CcdNative.CreateHeader<CcdNative.AdvancedColorInfo2>(
                    GetAdvancedColorInfo2, route.Value.Adapter, route.Value.TargetId)
            };
            if (CcdNative.GetAdvancedColorInfo2(ref request) == 0)
                return new(true, request.Value, request.ColorEncoding,
                    request.BitsPerColorChannel, request.ActiveColorMode, white,
                    route.Value.Token);
        }

        var legacy = new CcdNative.AdvancedColorInfo
        {
            Header = CcdNative.CreateHeader<CcdNative.AdvancedColorInfo>(GetAdvancedColorInfo,
                route.Value.Adapter, route.Value.TargetId)
        };
        return CcdNative.GetAdvancedColorInfo(ref legacy) == 0
            ? new(false, legacy.Value, legacy.ColorEncoding,
                legacy.BitsPerColorChannel, null, white, route.Value.Token)
            : null;
    }

    private static (CcdNative.Luid Adapter, uint TargetId, string Token)? Resolve(
        DisplayConnectionEvidence? connection)
    {
        if (connection?.AdapterId is null || connection.TargetId is null
            || connection.MonitorDevicePath is null) return null;
        foreach (var path in ActivePaths())
        {
            var target = new CcdNative.TargetName
            {
                Header = CcdNative.CreateHeader<CcdNative.TargetName>(2,
                    path.Target.Adapter, path.Target.Id)
            };
            if (CcdNative.GetTargetName(ref target) != 0
                || !string.Equals(path.Target.Adapter.ToString(), connection.AdapterId,
                    StringComparison.OrdinalIgnoreCase)
                || path.Target.Id != connection.TargetId.Value
                || !string.Equals(target.DevicePath, connection.MonitorDevicePath,
                    StringComparison.OrdinalIgnoreCase)) continue;
            var token = string.Join("|", path.Target.Adapter, path.Target.Id,
                target.DevicePath, connection.ConnectorInstance);
            return (path.Target.Adapter, path.Target.Id, token);
        }
        return null;
    }

    private static IReadOnlyList<CcdNative.PathInfo> ActivePaths()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var result = CcdNative.GetDisplayConfigBufferSizes(CcdNative.QueryFlags,
                out var pathCount, out var modeCount);
            if (result != 0)
                throw new ExternalException("Could not size the active display routes.", result);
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
