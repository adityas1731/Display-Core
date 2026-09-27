using System.Runtime.InteropServices;

namespace DisplayCore.Platform.Windows.Displays;

// Layouts match wingdi.h. Native mode union is 48 bytes, aligned on 8 bytes.
internal static class CcdNative
{
    internal const uint QueryFlags = 0x2 | 0x10; // ONLY_ACTIVE_PATHS | VIRTUAL_MODE_AWARE
    internal const uint QueryAllFlags = 0x1 | 0x10; // ALL_PATHS | VIRTUAL_MODE_AWARE
    internal const uint PathActive = 0x1;
    internal const uint PathSupportVirtualMode = 0x8;
    internal const uint UseSupplied = 0x20;
    internal const uint Validate = 0x40;
    internal const uint Apply = 0x80;
    internal const uint SaveToDatabase = 0x200;
    internal const uint AllowChanges = 0x400;
    internal const uint TopologyExtend = 0x4;
    internal const uint PathPersistIfRequired = 0x800;
    internal const uint VirtualModeAware = 0x8000;
    internal const int InsufficientBuffer = 122;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Luid
    {
        public uint Low;
        public int High;
        public override readonly string ToString() => $"{unchecked((uint)High):X8}:{Low:X8}";
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rational { public uint Numerator, Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SourceInfo { public Luid Adapter; public uint Id, ModeIndex, StatusFlags; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TargetInfo
    {
        public Luid Adapter;
        public uint Id, ModeIndex, Technology, Rotation, Scaling;
        public Rational RefreshRate;
        public uint ScanLineOrdering;
        public int Available;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PathInfo { public SourceInfo Source; public TargetInfo Target; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SourceMode { public uint Width, Height, PixelFormat; public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Size2D { public uint Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PointL { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct VideoSignalInfo
    {
        public ulong PixelRate;
        public Rational HorizontalSyncFrequency, VerticalSyncFrequency;
        public Size2D ActiveSize, TotalSize;
        public uint VideoStandard, ScanLineOrdering;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TargetMode { public VideoSignalInfo SignalInfo; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DesktopImageInfo
    {
        public PointL PathSourceSize;
        public Rect DesktopImageRegion;
        public Rect DesktopImageClip;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    internal struct ModeInfo
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(4)] public uint Id;
        [FieldOffset(8)] public Luid Adapter;
        [FieldOffset(16)] public SourceMode Source;
        [FieldOffset(16)] public TargetMode Target;
        [FieldOffset(16)] public DesktopImageInfo DesktopImage;
        // Gives the union its native UINT64 alignment, even when only reading source modes.
        [FieldOffset(16)] public ulong PixelRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Header { public uint Type, Size; public Luid Adapter; public uint Id; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct SourceName
    {
        public Header Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct TargetName
    {
        public Header Header;
        public uint Flags, Technology;
        public ushort Manufacturer, Product;
        public uint ConnectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct AdapterName
    {
        public Header Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AdvancedColorInfo
    {
        public Header Header;
        public uint Value;
        public uint ColorEncoding;
        public uint BitsPerColorChannel;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AdvancedColorInfo2
    {
        public Header Header;
        public uint Value;
        public uint ColorEncoding;
        public uint BitsPerColorChannel;
        public uint ActiveColorMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SdrWhiteLevel
    {
        public Header Header;
        public uint Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TargetPreferredMode
    {
        public Header Header;
        public uint Width;
        public uint Height;
        public TargetMode TargetMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SourceDpiScaleGet
    {
        public Header Header;
        public int MinimumRelativeStep;
        public int CurrentRelativeStep;
        public int MaximumRelativeStep;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SourceDpiScaleSet
    {
        public Header Header;
        public int RelativeStep;
    }

    internal static Header CreateHeader<T>(uint type, Luid adapter, uint id) where T : struct
        => new() { Type = type, Size = (uint)Marshal.SizeOf<T>(), Adapter = adapter, Id = id };

    [DllImport("user32.dll")]
    internal static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

    [DllImport("user32.dll")]
    internal static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] PathInfo[] paths,
        ref uint modeCount, [Out] ModeInfo[] modes, nint topologyId);

    [DllImport("user32.dll")]
    internal static extern int SetDisplayConfig(uint pathCount, [In] PathInfo[] paths,
        uint modeCount, [In] ModeInfo[] modes, uint flags);

    [DllImport("user32.dll", EntryPoint = "SetDisplayConfig")]
    internal static extern int SetDisplayConfigTopology(uint pathCount, nint paths,
        uint modeCount, nint modes, uint flags);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    internal static extern int GetSourceName(ref SourceName request);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    internal static extern int GetTargetName(ref TargetName request);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    internal static extern int GetAdapterName(ref AdapterName request);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    internal static extern int GetAdvancedColorInfo(ref AdvancedColorInfo request);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    internal static extern int GetAdvancedColorInfo2(ref AdvancedColorInfo2 request);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    internal static extern int GetSdrWhiteLevel(ref SdrWhiteLevel request);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    internal static extern int GetTargetPreferredMode(ref TargetPreferredMode request);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    internal static extern int GetSourceDpiScale(ref SourceDpiScaleGet request);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigSetDeviceInfo")]
    internal static extern int SetSourceDpiScale(ref SourceDpiScaleSet request);
}
