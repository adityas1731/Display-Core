using System.Collections.Concurrent;
using System.Management;
using System.Runtime.InteropServices;
using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DisplayCore.Platform.Windows.Displays;

internal sealed record NativeBrightnessProbe(BrightnessBackend Backend, uint Minimum,
    uint Current, uint Maximum, IReadOnlyList<byte> Levels, string RouteToken);
internal sealed record NativeBrightnessWrite(bool Succeeded, uint? Observed,
    int ErrorCode = 0);
internal interface IWindowsBrightnessBackend
{
    NativeBrightnessProbe? Probe(DisplayConnectionEvidence? connection);
    NativeBrightnessWrite Set(DisplayConnectionEvidence? connection, string expectedRoute,
        uint rawValue);
}

public sealed class WindowsDisplayBrightnessService : IDisplayBrightnessService
{
    private readonly IDisplayProvider _displays;
    private readonly IWindowsBrightnessBackend _backend;
    private readonly ILogger<WindowsDisplayBrightnessService> _logger;
    private readonly ConcurrentDictionary<DisplayIdentity, SemaphoreSlim> _gates = new();
    private readonly ConcurrentDictionary<DisplayIdentity,
        (DateTimeOffset Captured, BrightnessCapability Capability)> _cache = new();

    public WindowsDisplayBrightnessService(IDisplayProvider displays,
        ILogger<WindowsDisplayBrightnessService>? logger = null)
        : this(displays, new WindowsBrightnessBackend(), logger) { }
    internal WindowsDisplayBrightnessService(IDisplayProvider displays,
        IWindowsBrightnessBackend backend,
        ILogger<WindowsDisplayBrightnessService>? logger = null)
    { _displays = displays; _backend = backend; _logger = logger ?? NullLogger<WindowsDisplayBrightnessService>.Instance; }

    public async Task<BrightnessCapability> GetAsync(DisplayIdentity displayId,
        CancellationToken cancellationToken = default)
    {
        if (_cache.TryGetValue(displayId, out var cached)
            && DateTimeOffset.UtcNow - cached.Captured < TimeSpan.FromSeconds(5))
            return cached.Capability;
        var gate = _gates.GetOrAdd(displayId, _ => new(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var entry = await Resolve(displayId, cancellationToken);
            if (entry.ConnectionEvidence?.Connection != DisplayConnection.Internal)
            {
                var unsupported = BrightnessCapability.Unsupported(
                    "External monitor brightness is disabled because the DDC/CI route is not reliable.");
                _cache[displayId] = (DateTimeOffset.UtcNow, unsupported);
                return unsupported;
            }
            var probe = _backend.Probe(entry.ConnectionEvidence);
            if (probe is null) return BrightnessCapability.Unsupported(
                "No unambiguous documented brightness backend is available.");
            // Discovery must never write to hardware. A valid documented route becomes writable,
            // but mutation only occurs after an explicit user gesture and is reread/verified.
            var writable = probe.Backend == BrightnessBackend.IntegratedWmi && IsValid(probe);
            var result = Map(probe, writable);
            _cache[displayId] = (DateTimeOffset.UtcNow, result);
            _logger.LogInformation(
                "BRIGHTNESS capability display={DisplayId}; backend={Backend}; current={Current}; min={Minimum}; max={Maximum}; routeStatus=resolved; editable={Editable}.",
                displayId, result.Backend, result.CurrentPercent, probe.Minimum, probe.Maximum,
                result.CanWrite);
            return result;
        }
        catch (Exception exception) when (exception is DisplayDiscoveryException
            or ManagementException or ExternalException or InvalidOperationException
            or PlatformNotSupportedException)
        {
            _logger.LogWarning(exception,
                "BRIGHTNESS capability display={DisplayId}; result=unsupported.", displayId);
            return BrightnessCapability.Unsupported(exception.Message);
        }
        finally { gate.Release(); }
    }

    public async Task<BrightnessSetResult> SetAsync(DisplayIdentity displayId, uint percent,
        CancellationToken cancellationToken = default)
    {
        var gate = _gates.GetOrAdd(displayId, _ => new(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var entry = await Resolve(displayId, cancellationToken);
            if (entry.ConnectionEvidence?.Connection != DisplayConnection.Internal)
                return new(false, false, false, false, null,
                    "External monitor brightness is disabled because its DDC/CI route is not reliable.");
            var before = _backend.Probe(entry.ConnectionEvidence);
            if (before is null || before.Backend != BrightnessBackend.IntegratedWmi
                || !IsValid(before))
                return new(false, false, false, false, null,
                    "The display did not report a safe, unambiguous brightness range.");
            var raw = Raw(percent, before.Minimum, before.Maximum, before.Levels);
            _logger.LogInformation(
                "BRIGHTNESS apply display={DisplayId}; backend={Backend}; requested={Requested}; raw={Raw}.",
                displayId, before.Backend, percent, raw);
            var write = _backend.Set(entry.ConnectionEvidence, before.RouteToken, raw);
            var observed = await ReadAfterWrite(entry.ConnectionEvidence, raw, cancellationToken);
            var verified = write.Succeeded && observed is not null
                && observed.Backend == before.Backend
                && observed.RouteToken == before.RouteToken
                && observed.Current == raw;
            if (verified)
            {
                var normalized = Percent(observed!.Current, observed.Minimum, observed.Maximum);
                _cache[displayId] = (DateTimeOffset.UtcNow, Map(observed, true));
                _logger.LogInformation("BRIGHTNESS verify display={DisplayId}; observed={Observed}; result=success.", displayId, normalized);
                return new(true, true, false, false, normalized);
            }
            var restore = _backend.Set(entry.ConnectionEvidence, before.RouteToken, before.Current);
            var restored = await ReadAfterWrite(entry.ConnectionEvidence, before.Current,
                cancellationToken);
            var restorationVerified = restore.Succeeded && restored is not null
                && restored.Backend == before.Backend
                && restored.RouteToken == before.RouteToken
                && restored.Current == before.Current;
            _logger.LogWarning(
                "BRIGHTNESS rollback display={DisplayId}; setter={Setter}; observedRaw={Observed}; restoration={Restoration}.",
                displayId, write.Succeeded, observed?.Current, restorationVerified);
            return new(false, false, true, restorationVerified,
                observed is null ? null : Percent(observed.Current, observed.Minimum, observed.Maximum),
                "Windows did not report the requested brightness after the write.");
        }
        finally { gate.Release(); }
    }

    internal static BrightnessCapability Map(NativeBrightnessProbe probe, bool writable) =>
        new(BrightnessCapabilityState.Supported, probe.Backend,
            Percent(probe.Current, probe.Minimum, probe.Maximum), 0, 100,
            probe.Backend == BrightnessBackend.IntegratedWmi
                ? probe.Levels.Select(level => (byte)Percent(level, probe.Minimum, probe.Maximum)).Distinct().ToArray()
                : [], writable, probe.RouteToken,
            writable ? null : "Physical mutation and restoration were not verified.");
    internal static bool IsValid(NativeBrightnessProbe probe) =>
        probe.Backend == BrightnessBackend.IntegratedWmi
        && probe.Maximum > probe.Minimum
        && probe.Current >= probe.Minimum
        && probe.Current <= probe.Maximum
        && !string.IsNullOrWhiteSpace(probe.RouteToken);
    internal static uint Percent(uint raw, uint min, uint max) => max <= min ? 0
        : (uint)Math.Round((raw - min) * 100d / (max - min), MidpointRounding.AwayFromZero);
    internal static uint Raw(uint percent, uint min, uint max, IReadOnlyList<byte> levels)
    {
        percent = Math.Min(100, percent);
        var raw = min + (uint)Math.Round(percent / 100d * (max - min), MidpointRounding.AwayFromZero);
        return levels.Count == 0 ? raw : levels.OrderBy(level => Math.Abs(level - (long)raw)).First();
    }

    private async Task<DisplayEntry> Resolve(DisplayIdentity id, CancellationToken token)
    {
        var snapshot = await _displays.GetDisplaysAsync(token);
        return snapshot.Displays.SingleOrDefault(candidate => candidate.Display.IsActive
            && candidate.Identity is { Id: var found,
                Result: IdentityResult.New or IdentityResult.Matched,
                Confidence: IdentityConfidence.Strong or IdentityConfidence.Exact } && found == id)
            ?? throw new DisplayDiscoveryException("The selected display identity is stale or ambiguous.");
    }

    private async Task<NativeBrightnessProbe?> ReadAfterWrite(DisplayConnectionEvidence? connection,
        uint expected, CancellationToken token)
    {
        NativeBrightnessProbe? observed = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await Task.Delay(attempt == 0 ? 200 : 300, token);
            observed = _backend.Probe(connection);
            if (observed?.Current == expected) break;
        }
        return observed;
    }
}

internal sealed class WindowsBrightnessBackend : IWindowsBrightnessBackend
{
    public NativeBrightnessProbe? Probe(DisplayConnectionEvidence? connection) =>
        connection?.Connection == DisplayConnection.Internal ? ProbeWmi(connection) : ProbeDdc(connection);

    public NativeBrightnessWrite Set(DisplayConnectionEvidence? connection, string expectedRoute,
        uint rawValue)
    {
        var current = Probe(connection);
        if (current is null || current.RouteToken != expectedRoute) return new(false, null);
        return current.Backend == BrightnessBackend.IntegratedWmi
            ? SetWmi(connection!, rawValue) : SetDdc(connection!, rawValue);
    }

    private static NativeBrightnessProbe? ProbeWmi(DisplayConnectionEvidence connection)
    {
        var matches = WmiObjects("WmiMonitorBrightness").Cast<ManagementObject>()
            .Where(item => item["Active"] is true && MatchesWmi(item, connection)).ToArray();
        if (matches.Length != 1) return null;
        using var item = matches[0];
        var levels = ((byte[])item["Level"]).Distinct().Order().ToArray();
        var current = (byte)item["CurrentBrightness"];
        var instance = (string)item["InstanceName"];
        return new(BrightnessBackend.IntegratedWmi, levels.FirstOrDefault(), current,
            levels.LastOrDefault(), levels, "WMI|" + instance);
    }

    private static NativeBrightnessWrite SetWmi(DisplayConnectionEvidence connection, uint value)
    {
        var matches = WmiObjects("WmiMonitorBrightnessMethods").Cast<ManagementObject>()
            .Where(item => item["Active"] is true && MatchesWmi(item, connection)).ToArray();
        if (matches.Length != 1) return new(false, null);
        using var method = matches[0];
        using var input = method.GetMethodParameters("WmiSetBrightness");
        input["Timeout"] = 1u; input["Brightness"] = (byte)value;
        using var output = method.InvokeMethod("WmiSetBrightness", input, null);
        var returned = output?["ReturnValue"];
        return new(returned is null || Convert.ToUInt32(returned) == 0, null);
    }

    private static ManagementObjectCollection WmiObjects(string className)
    {
        var searcher = new ManagementObjectSearcher("root\\wmi", $"SELECT * FROM {className}");
        return searcher.Get();
    }

    private static bool MatchesWmi(ManagementObject item, DisplayConnectionEvidence connection)
    {
        var instance = item["InstanceName"] as string;
        var path = connection.MonitorDevicePath;
        if (instance is null || path is null) return false;
        var parts = path.Split('#');
        return parts.Length > 1 && instance.Contains(parts[1], StringComparison.OrdinalIgnoreCase);
    }

    private static NativeBrightnessProbe? ProbeDdc(DisplayConnectionEvidence? connection)
    {
        using var physical = PhysicalMonitor.TryOpen(connection?.SourceName);
        if (physical is null || !physical.HasBrightness) return null;
        if (!GetMonitorBrightness(physical.Handle, out var min, out var current, out var max)) return null;
        return new(BrightnessBackend.ExternalDdcCi, min, current, max, [],
            $"DDC|{connection!.SourceName}|{physical.Description}");
    }

    private static NativeBrightnessWrite SetDdc(DisplayConnectionEvidence connection, uint value)
    {
        using var physical = PhysicalMonitor.TryOpen(connection.SourceName);
        if (physical is null || !physical.HasBrightness) return new(false, null);
        var success = SetMonitorBrightness(physical.Handle, value);
        return new(success, null, success ? 0 : Marshal.GetLastWin32Error());
    }

    private sealed class PhysicalMonitor : IDisposable
    {
        public IntPtr Handle { get; }
        public string Description { get; }
        public bool HasBrightness { get; }
        private PhysicalMonitor(IntPtr handle, string description, bool brightness)
        { Handle = handle; Description = description; HasBrightness = brightness; }
        public static PhysicalMonitor? TryOpen(string? source)
        {
            if (source is null) return null;
            IntPtr found = IntPtr.Zero;
            MonitorEnum callback = (IntPtr monitor, IntPtr dc, ref Rect rect, IntPtr data) =>
            {
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                if (GetMonitorInfo(monitor, ref info)
                    && string.Equals(info.DeviceName, source, StringComparison.OrdinalIgnoreCase))
                    found = monitor;
                return true;
            };
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
            if (found == IntPtr.Zero || !GetNumberOfPhysicalMonitorsFromHMONITOR(found, out var count)
                || count != 1) return null;
            var monitors = new PhysicalMonitorNative[count];
            if (!GetPhysicalMonitorsFromHMONITOR(found, count, monitors)) return null;
            if (!GetMonitorCapabilities(monitors[0].Handle, out var caps, out _))
            { DestroyPhysicalMonitors(count, monitors); return null; }
            return new(monitors[0].Handle, monitors[0].Description, (caps & 2) != 0);
        }
        public void Dispose() => DestroyPhysicalMonitor(Handle);
    }

    private delegate bool MonitorEnum(IntPtr monitor, IntPtr dc, ref Rect rect, IntPtr data);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct MonitorInfo
    { public int Size; public Rect Monitor, Work; public uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct PhysicalMonitorNative
    { public IntPtr Handle; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description; }
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnum callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitorNative[] monitors);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool DestroyPhysicalMonitor(IntPtr monitor);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitorNative[] monitors);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetMonitorCapabilities(IntPtr monitor, out uint capabilities, out uint temperatures);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool GetMonitorBrightness(IntPtr monitor, out uint minimum, out uint current, out uint maximum);
    [DllImport("dxva2.dll", SetLastError = true)] private static extern bool SetMonitorBrightness(IntPtr monitor, uint value);
}
