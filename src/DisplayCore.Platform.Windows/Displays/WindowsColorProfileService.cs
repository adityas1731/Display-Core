using System.Runtime.InteropServices;
using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DisplayCore.Platform.Windows.Displays;

internal sealed record WindowsColorProfileProbe(IReadOnlyList<string> Profiles,
    string? StandardDefault, string? ExtendedDefault, DisplayColorProfileScope Scope,
    string RouteToken);

internal interface IWindowsColorProfileBackend
{
    WindowsColorProfileProbe? Probe(DisplayConnectionEvidence? connection);
}

public sealed class WindowsColorProfileService : IColorProfileService
{
    private readonly IDisplayProvider _displays;
    private readonly IWindowsColorProfileBackend _backend;
    private readonly ILogger<WindowsColorProfileService> _logger;

    public WindowsColorProfileService(IDisplayProvider displays,
        ILogger<WindowsColorProfileService>? logger = null)
        : this(displays, new WindowsColorProfileBackend(), logger) { }

    internal WindowsColorProfileService(IDisplayProvider displays,
        IWindowsColorProfileBackend backend,
        ILogger<WindowsColorProfileService>? logger = null)
    {
        _displays = displays;
        _backend = backend;
        _logger = logger ?? NullLogger<WindowsColorProfileService>.Instance;
    }

    public async Task<ColorProfileCapability> GetAsync(DisplayIdentity displayId,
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
            _logger.Log(capability.IsSupported ? LogLevel.Information : LogLevel.Warning,
                "COLOR_PROFILE capability display={DisplayId}; associated={Count}; standardDefault={Standard}; extendedDefault={Extended}; scope={Scope}; routeStatus={RouteStatus}; editable={Editable}.",
                displayId, capability.AssociatedProfiles.Count,
                FileName(capability.DefaultStandardProfile),
                FileName(capability.DefaultExtendedProfile), capability.Scope,
                capability.RouteToken is null ? "unresolved" : "resolved",
                capability.CanSetDefault);
            return capability;
        }
        catch (Exception exception) when (exception is DisplayDiscoveryException
            or ExternalException or InvalidOperationException)
        {
            _logger.LogWarning(exception,
                "COLOR_PROFILE capability display={DisplayId}; result=unsupported; routeStatus=unresolved.",
                displayId);
            return ColorProfileCapability.Unsupported(exception.Message);
        }
    }

    internal static ColorProfileCapability Map(WindowsColorProfileProbe? probe)
    {
        if (probe is null)
            return ColorProfileCapability.Unsupported("The display profile route is unavailable.");
        var profiles = probe.Profiles.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => new DisplayColorProfile(name, FileName(name), Kind(name, probe)))
            .OrderBy(profile => profile.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
        // ColorProfileGetDisplayList returns a combined association list and does not expose
        // STANDARD/EXTENDED membership for non-default entries. Mutation therefore stays
        // disabled until a requested entry can be classified and round-trip proven safely.
        return new(true, profiles, probe.StandardDefault, probe.ExtendedDefault,
            probe.Scope, false, probe.RouteToken,
            "Windows does not expose STANDARD/EXTENDED membership for non-default list entries.");
    }

    private static DisplayColorProfileKind Kind(string name, WindowsColorProfileProbe probe)
    {
        var standard = string.Equals(name, probe.StandardDefault, StringComparison.OrdinalIgnoreCase);
        var extended = string.Equals(name, probe.ExtendedDefault, StringComparison.OrdinalIgnoreCase);
        return standard && !extended ? DisplayColorProfileKind.Standard
            : extended && !standard ? DisplayColorProfileKind.Extended
            : DisplayColorProfileKind.Unknown;
    }

    private static string FileName(string? path) =>
        string.IsNullOrWhiteSpace(path) ? "none" : Path.GetFileName(path);
}

internal sealed class WindowsColorProfileBackend : IWindowsColorProfileBackend
{
    private const int CurrentUser = 1;
    private const int Icc = 0;
    private const int Standard = 7;
    private const int Extended = 8;

    public WindowsColorProfileProbe? Probe(DisplayConnectionEvidence? connection)
    {
        if (Environment.OSVersion.Version.Build < 20348) return null;
        var route = Resolve(connection);
        if (route is null) return null;
        var scope = CurrentUser;
        if (ColorProfileGetDisplayUserScope(route.Value.Adapter, route.Value.SourceId,
                out var reportedScope) >= 0) scope = reportedScope;
        var profiles = ReadList(scope, route.Value.Adapter, route.Value.SourceId);
        var standard = ReadDefault(scope, route.Value.Adapter, route.Value.SourceId, Standard);
        var extended = ReadDefault(scope, route.Value.Adapter, route.Value.SourceId, Extended);
        return new(profiles, standard, extended,
            scope == CurrentUser ? DisplayColorProfileScope.CurrentUser
                : DisplayColorProfileScope.System, route.Value.Token);
    }

    private static IReadOnlyList<string> ReadList(int scope, CcdNative.Luid adapter, uint sourceId)
    {
        var hr = ColorProfileGetDisplayList(scope, adapter, sourceId, out var list, out var count);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        try
        {
            var result = new List<string>((int)count);
            for (var index = 0; index < count; index++)
            {
                var value = Marshal.PtrToStringUni(Marshal.ReadIntPtr(list, index * IntPtr.Size));
                if (!string.IsNullOrWhiteSpace(value)) result.Add(value);
            }
            return result;
        }
        finally { if (list != IntPtr.Zero) LocalFree(list); }
    }

    private static string? ReadDefault(int scope, CcdNative.Luid adapter, uint sourceId,
        int subtype)
    {
        var hr = ColorProfileGetDisplayDefault(scope, adapter, sourceId, Icc, subtype,
            out var value);
        if (hr < 0) return null;
        try { return Marshal.PtrToStringUni(value); }
        finally { if (value != IntPtr.Zero) LocalFree(value); }
    }

    private static (CcdNative.Luid Adapter, uint SourceId, string Token)? Resolve(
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
            return (path.Target.Adapter, path.Source.Id,
                string.Join("|", path.Target.Adapter, path.Source.Id, path.Target.Id,
                    target.DevicePath));
        }
        return null;
    }

    private static IReadOnlyList<CcdNative.PathInfo> ActivePaths()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var result = CcdNative.GetDisplayConfigBufferSizes(CcdNative.QueryFlags,
                out var pathCount, out var modeCount);
            if (result != 0) throw new ExternalException("Could not size display routes.", result);
            var paths = new CcdNative.PathInfo[pathCount];
            var modes = new CcdNative.ModeInfo[modeCount];
            result = CcdNative.QueryDisplayConfig(CcdNative.QueryFlags, ref pathCount,
                paths, ref modeCount, modes, 0);
            if (result == 0) return paths.Take((int)pathCount).ToArray();
            if (result != CcdNative.InsufficientBuffer)
                throw new ExternalException("Could not read display routes.", result);
        }
        throw new InvalidOperationException("The active display routes kept changing.");
    }

    [DllImport("mscms.dll")]
    private static extern int ColorProfileGetDisplayList(int scope, CcdNative.Luid adapter,
        uint sourceId, out IntPtr profileList, out uint profileCount);
    [DllImport("mscms.dll")]
    private static extern int ColorProfileGetDisplayDefault(int scope, CcdNative.Luid adapter,
        uint sourceId, int profileType, int profileSubType, out IntPtr profileName);
    [DllImport("mscms.dll")]
    private static extern int ColorProfileGetDisplayUserScope(CcdNative.Luid adapter,
        uint sourceId, out int scope);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
