using System.ComponentModel;
using System.Runtime.InteropServices;
using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;

namespace DisplayCore.Platform.Windows.Displays;

public sealed class WindowsDisplayModeCatalog(IDisplayProvider displays) : IDisplayModeCatalog
{
    public async Task<DisplayModeCatalogResult> GetModesAsync(DisplayIdentity displayId,
        CancellationToken cancellationToken = default)
    {
        var entry = await WindowsDisplaySettingsResolver.ResolveAsync(displays, displayId, cancellationToken);
        var source = entry.ConnectionEvidence?.SourceName;
        if (string.IsNullOrWhiteSpace(source))
            throw new DisplayDiscoveryException("Windows did not expose a current source for the selected display.");
        var preferred = WindowsDisplayPathInfo.TryReadPreferredResolution(entry.ConnectionEvidence);
        var modes = DxgiDisplayModes.Read(source, cancellationToken)
            .Where(mode => mode.Resolution.Width > 0 && mode.Resolution.Height > 0
                && mode.RefreshRate.Numerator > 0 && mode.RefreshRate.Denominator > 0)
            .DistinctBy(mode => (mode.Resolution, mode.RefreshRate))
            .Select(mode => mode with { IsPreferred = mode.Resolution == (preferred ?? entry.Display.Resolution) })
            .ToList();
        // DXGI can be unavailable for indirect/remote outputs. The currently validated CCD
        // mode is still a documented, exact rational combination and must remain selectable.
        if (!modes.Any(mode => mode.Resolution == entry.Display.Resolution
                && mode.RefreshRate == entry.Display.RefreshRate))
            modes.Add(new(entry.Display.Resolution, entry.Display.RefreshRate, true));
        return new(modes.OrderByDescending(mode => mode.Resolution.Width * (ulong)mode.Resolution.Height)
            .ThenByDescending(mode => mode.RefreshRate.Hertz).ToArray());
    }
}

public sealed class WindowsDisplayAdvancedInfoProvider(IDisplayProvider displays) : IDisplayAdvancedInfoProvider
{
    public async Task<DisplayAdvancedInfo> GetInfoAsync(DisplayIdentity displayId,
        CancellationToken cancellationToken = default)
    {
        var entry = await WindowsDisplaySettingsResolver.ResolveAsync(displays, displayId, cancellationToken);
        var connection = entry.ConnectionEvidence;
        var native = !string.IsNullOrWhiteSpace(connection?.SourceName)
            ? DxgiDisplayModes.ReadOutput(connection.SourceName!, cancellationToken) : null;
        var signal = WindowsDisplayPathInfo.TryRead(connection);
        var color = WindowsDisplayPathInfo.TryReadColor(connection);
        return new(
            native?.ScalePercent,
            entry.Display.Resolution,
            signal?.ActiveSignalResolution,
            native?.BitsPerColor ?? (color is { BitsPerColorChannel: > 0 } ? color.BitsPerColorChannel : null),
            color?.Encoding,
            native?.ColorSpace ?? color?.ColorSpace,
            native?.AdapterName,
            ConnectorName(entry.Display.Connection),
            signal?.DynamicRefreshState);
    }

    private static string? ConnectorName(DisplayConnection connection) => connection == DisplayConnection.Unknown
        ? null : connection switch
        {
            DisplayConnection.Internal => "Internal display",
            DisplayConnection.DisplayPort => "DisplayPort",
            DisplayConnection.Hdmi => "HDMI",
            DisplayConnection.IndirectWired => "Indirect wired",
            DisplayConnection.IndirectVirtual => "Indirect virtual",
            _ => connection.ToString()
        };
}

internal static class WindowsDisplaySettingsResolver
{
    internal static async Task<DisplayEntry> ResolveAsync(IDisplayProvider provider,
        DisplayIdentity displayId, CancellationToken cancellationToken)
    {
        var snapshot = await provider.GetDisplaysAsync(cancellationToken);
        return snapshot.Displays.SingleOrDefault(entry => entry.Display.IsActive && entry.Identity is
        {
            Id: var id,
            Result: IdentityResult.New or IdentityResult.Matched,
            Confidence: IdentityConfidence.Strong or IdentityConfidence.Exact
        } && id == displayId) ?? throw new DisplayDiscoveryException(
            "The selected display no longer has a unique trusted persistent identity.");
    }
}

internal sealed record WindowsOutputInfo(string AdapterName, uint? ScalePercent,
    uint? BitsPerColor, string? ColorSpace);

internal static class DxgiDisplayModes
{
    private const int DxgiErrorNotFound = unchecked((int)0x887A0002);
    private const uint FormatR8G8B8A8Unorm = 28;
    private const uint EnumModesInterlacedAndScaling = 3;

    internal static IReadOnlyList<DisplayModeOption> Read(string sourceName,
        CancellationToken cancellationToken)
    {
        var result = new List<DisplayModeOption>();
        VisitOutputs(sourceName, cancellationToken, (_, output) =>
        {
            var getModes = Method<GetDisplayModeListDelegate>(output, 8);
            uint count = 0;
            var hr = getModes(output, FormatR8G8B8A8Unorm, EnumModesInterlacedAndScaling,
                ref count, nint.Zero);
            if (hr < 0 || count == 0) return;
            var size = Marshal.SizeOf<DxgiModeDesc>();
            var buffer = Marshal.AllocHGlobal(checked(size * (int)count));
            try
            {
                hr = getModes(output, FormatR8G8B8A8Unorm, EnumModesInterlacedAndScaling,
                    ref count, buffer);
                if (hr < 0) return;
                for (var index = 0; index < count; index++)
                {
                    var mode = Marshal.PtrToStructure<DxgiModeDesc>(buffer + index * size);
                    result.Add(new(new(mode.Width, mode.Height),
                        new(mode.RefreshRate.Numerator, mode.RefreshRate.Denominator)));
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        });
        return result;
    }

    internal static WindowsOutputInfo? ReadOutput(string sourceName,
        CancellationToken cancellationToken)
    {
        WindowsOutputInfo? result = null;
        VisitOutputs(sourceName, cancellationToken, (adapter, output) =>
        {
            var adapterDescription = new DxgiAdapterDesc1();
            if (Method<GetAdapterDescriptionDelegate>(adapter, 10)(adapter, ref adapterDescription) < 0)
                return;
            var outputDescription = new DxgiOutputDesc();
            if (Method<GetOutputDescriptionDelegate>(output, 7)(output, ref outputDescription) < 0)
                return;
            uint? scale = null;
            if (outputDescription.Monitor != 0
                && GetDpiForMonitor(outputDescription.Monitor, 0, out var dpiX, out _) == 0)
                scale = (uint)Math.Round(dpiX * 100d / 96d);
            uint? bitsPerColor = null;
            string? colorSpace = null;
            var output6Id = new Guid("068346E8-AAEC-4B84-ADD7-137F513F77A1");
            if (Method<QueryInterfaceDelegate>(output, 0)(output, ref output6Id, out var output6) >= 0
                && output6 != 0)
            {
                try
                {
                    var description1 = new DxgiOutputDesc1();
                    if (Method<GetOutputDescription1Delegate>(output6, 27)(output6, ref description1) >= 0)
                    {
                        bitsPerColor = description1.BitsPerColor > 0 ? description1.BitsPerColor : null;
                        colorSpace = ColorSpaceName(description1.ColorSpace);
                    }
                }
                finally { Marshal.Release(output6); }
            }
            result = new(adapterDescription.Description.TrimEnd('\0'), scale, bitsPerColor, colorSpace);
        });
        return result;
    }

    private static string? ColorSpaceName(uint value) => value switch
    {
        0 or 20 => "sRGB / Rec. 709",
        1 => "scRGB",
        3 or 10 or 11 or 17 or 21 or 23 => "Rec. 2020",
        12 or 13 or 14 or 16 => "HDR10 / Rec. 2020",
        18 or 19 => "HLG / Rec. 2020",
        <= 25 => $"DXGI color space {value}",
        _ => null
    };

    private static void VisitOutputs(string sourceName, CancellationToken cancellationToken,
        Action<nint, nint> visit)
    {
        var iid = new Guid("770AAE78-F26F-4DBA-A829-253C83D1B387"); // IDXGIFactory1
        var hr = CreateDXGIFactory1(ref iid, out var factory);
        if (hr < 0 || factory == 0) return;
        try
        {
            var enumAdapters = Method<EnumAdapters1Delegate>(factory, 12);
            for (uint adapterIndex = 0; ; adapterIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hr = enumAdapters(factory, adapterIndex, out var adapter);
                if (hr == DxgiErrorNotFound) break;
                if (hr < 0 || adapter == 0) break;
                try
                {
                    var enumOutputs = Method<EnumOutputsDelegate>(adapter, 7);
                    for (uint outputIndex = 0; ; outputIndex++)
                    {
                        hr = enumOutputs(adapter, outputIndex, out var output);
                        if (hr == DxgiErrorNotFound) break;
                        if (hr < 0 || output == 0) break;
                        try
                        {
                            var description = new DxgiOutputDesc();
                            if (Method<GetOutputDescriptionDelegate>(output, 7)(output, ref description) >= 0
                                && string.Equals(description.DeviceName.TrimEnd('\0'), sourceName,
                                    StringComparison.OrdinalIgnoreCase))
                                visit(adapter, output);
                        }
                        finally { Marshal.Release(output); }
                    }
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally { Marshal.Release(factory); }
    }

    private static T Method<T>(nint instance, int index) where T : Delegate
    {
        var table = Marshal.ReadIntPtr(instance);
        return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(table, index * IntPtr.Size));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rational { public uint Numerator, Denominator; }
    [StructLayout(LayoutKind.Sequential)]
    private struct DxgiModeDesc
    {
        public uint Width, Height;
        public Rational RefreshRate;
        public uint Format, ScanlineOrdering, Scaling;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DxgiOutputDesc
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public int Left, Top, Right, Bottom;
        public int AttachedToDesktop;
        public uint Rotation;
        public nint Monitor;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DxgiAdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public CcdNative.Luid AdapterLuid;
        public uint Flags;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DxgiOutputDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public int Left, Top, Right, Bottom;
        public int AttachedToDesktop;
        public uint Rotation;
        public nint Monitor;
        public uint BitsPerColor;
        public uint ColorSpace;
        public float RedPrimaryX, RedPrimaryY;
        public float GreenPrimaryX, GreenPrimaryY;
        public float BluePrimaryX, BluePrimaryY;
        public float WhitePointX, WhitePointY;
        public float MinLuminance, MaxLuminance, MaxFullFrameLuminance;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1Delegate(nint self, uint index, out nint adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumOutputsDelegate(nint self, uint index, out nint output);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDisplayModeListDelegate(nint self, uint format, uint flags,
        ref uint count, nint modes);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetOutputDescriptionDelegate(nint self, ref DxgiOutputDesc description);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetAdapterDescriptionDelegate(nint self, ref DxgiAdapterDesc1 description);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryInterfaceDelegate(nint self, ref Guid iid, out nint instance);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetOutputDescription1Delegate(nint self, ref DxgiOutputDesc1 description);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid iid, out nint factory);
    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);
}

internal sealed record WindowsSignalInfo(DisplayResolution ActiveSignalResolution,
    string? DynamicRefreshState);
internal sealed record WindowsColorInfo(uint BitsPerColorChannel, string? Encoding,
    string? ColorSpace);

internal static class WindowsDisplayPathInfo
{
    internal static WindowsSignalInfo? TryRead(DisplayConnectionEvidence? connection)
    {
        if (connection?.SourceName is null) return null;
        return ReadPath(connection.SourceName, (path, modes) =>
        {
            var index = path.Target.ModeIndex;
            if ((path.Flags & CcdNative.PathSupportVirtualMode) != 0) index &= 0xffff;
            if (index >= modes.Length || modes[index].Type != 2) return null;
            var active = modes[index].Target.SignalInfo.ActiveSize;
            var drr = Environment.OSVersion.Version.Build >= 22000
                ? (path.Flags & 0x10) != 0 ? "Enabled" : "Not active" : null;
            return new WindowsSignalInfo(new(active.Width, active.Height), drr);
        });
    }

    internal static WindowsColorInfo? TryReadColor(DisplayConnectionEvidence? connection)
    {
        if (connection?.SourceName is null) return null;
        return ReadPath(connection.SourceName, (path, _) =>
        {
            var request = new CcdNative.AdvancedColorInfo
            {
                Header = CcdNative.CreateHeader<CcdNative.AdvancedColorInfo>(9,
                    path.Target.Adapter, path.Target.Id)
            };
            if (CcdNative.GetAdvancedColorInfo(ref request) != 0) return null;
            var encoding = request.ColorEncoding switch
            {
                0 => "RGB", 1 => "YCbCr 4:4:4", 2 => "YCbCr 4:2:2", 3 => "YCbCr 4:2:0", _ => null
            };
            return new WindowsColorInfo(request.BitsPerColorChannel, encoding, null);
        });
    }

    internal static DisplayResolution? TryReadPreferredResolution(DisplayConnectionEvidence? connection)
    {
        if (connection?.SourceName is null) return null;
        return ReadPath<PreferredResolution>(connection.SourceName, (path, _) =>
        {
            var request = new CcdNative.TargetPreferredMode
            {
                Header = CcdNative.CreateHeader<CcdNative.TargetPreferredMode>(3,
                    path.Target.Adapter, path.Target.Id)
            };
            if (CcdNative.GetTargetPreferredMode(ref request) != 0
                || request.Width == 0 || request.Height == 0) return null;
            return new(new(request.Width, request.Height));
        })?.Resolution;
    }

    private sealed record PreferredResolution(DisplayResolution Resolution);

    private static T? ReadPath<T>(string sourceName,
        Func<CcdNative.PathInfo, CcdNative.ModeInfo[], T?> select) where T : class
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (CcdNative.GetDisplayConfigBufferSizes(CcdNative.QueryFlags,
                    out var pathCount, out var modeCount) != 0) return null;
            var paths = new CcdNative.PathInfo[pathCount];
            var modes = new CcdNative.ModeInfo[modeCount];
            var result = CcdNative.QueryDisplayConfig(CcdNative.QueryFlags, ref pathCount,
                paths, ref modeCount, modes, 0);
            if (result == CcdNative.InsufficientBuffer) continue;
            if (result != 0) return null;
            Array.Resize(ref modes, (int)modeCount);
            for (var index = 0; index < pathCount; index++)
            {
                var path = paths[index];
                var source = new CcdNative.SourceName
                {
                    Header = CcdNative.CreateHeader<CcdNative.SourceName>(1,
                        path.Source.Adapter, path.Source.Id)
                };
                if (CcdNative.GetSourceName(ref source) == 0
                    && string.Equals(source.Name, sourceName, StringComparison.OrdinalIgnoreCase))
                    return select(path, modes);
            }
            return null;
        }
        return null;
    }
}
