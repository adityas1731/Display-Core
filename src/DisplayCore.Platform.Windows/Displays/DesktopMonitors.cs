using System.Runtime.InteropServices;
using DisplayCore.Application.Displays;

namespace DisplayCore.Platform.Windows.Displays;

internal sealed record DesktopGeometry(int X, int Y, uint Width, uint Height, bool IsPrimary);

/// <summary>Joins CCD sources to physical-pixel desktop bounds and MONITORINFOF_PRIMARY.</summary>
internal static class DesktopMonitors
{
    internal static Dictionary<string, DesktopGeometry> Read()
    {
        var monitors = new Dictionary<string, DesktopGeometry>(StringComparer.OrdinalIgnoreCase);
        var previousDpiContext = SetThreadDpiAwarenessContext(new nint(-4)); // Per-monitor aware V2
        if (previousDpiContext == 0)
            throw new DisplayDiscoveryException("Could not enter a DPI-aware context to read physical desktop bounds.");
        try
        {
            var failed = false;
            MonitorEnumProc callback = (nint monitor, nint dc, ref Rect rectangle, nint data) =>
            {
                var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
                if (!GetMonitorInfo(monitor, ref info)) { failed = true; return false; }
                var bounds = info.Monitor;
                if (bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top) { failed = true; return false; }
                monitors[info.DeviceName] = new(bounds.Left, bounds.Top,
                    (uint)(bounds.Right - bounds.Left), (uint)(bounds.Bottom - bounds.Top), (info.Flags & 1) != 0);
                return true;
            };
            if (!EnumDisplayMonitors(0, 0, callback, 0) || failed)
                throw new DisplayDiscoveryException("EnumDisplayMonitors/GetMonitorInfo failed while reading desktop geometry. Refresh after the topology settles.");
            return monitors;
        }
        finally { SetThreadDpiAwarenessContext(previousDpiContext); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public uint Size;
        public Rect Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool MonitorEnumProc(nint monitor, nint dc, ref Rect rectangle, nint data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorEnumProc callback, nint data);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);
}
