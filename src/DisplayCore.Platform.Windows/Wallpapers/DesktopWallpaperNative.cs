using System.Runtime.InteropServices;

namespace DisplayCore.Platform.Windows.Wallpapers;

internal enum WallpaperPosition { Center, Tile, Stretch, Fit, Fill, Span }

// shobjidl_core.h vtable order. Returned LPWSTRs are owned by the caller (CoTaskMemFree).
[ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDesktopWallpaper
{
    [PreserveSig] int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
    [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out nint wallpaper);
    [PreserveSig] int GetMonitorDevicePathAt(uint index, out nint monitorId);
    [PreserveSig] int GetMonitorDevicePathCount(out uint count);
    [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out WallpaperRect rectangle);
    [PreserveSig] int SetBackgroundColor(uint color);
    [PreserveSig] int GetBackgroundColor(out uint color);
    [PreserveSig] int SetPosition(WallpaperPosition position);
    [PreserveSig] int GetPosition(out WallpaperPosition position);
    [PreserveSig] int SetSlideshow(nint items);
    [PreserveSig] int GetSlideshow(out nint items);
    [PreserveSig] int SetSlideshowOptions(uint options, uint tick);
    [PreserveSig] int GetSlideshowOptions(out uint options, out uint tick);
    [PreserveSig] int AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string monitorId, uint direction);
    [PreserveSig] int GetStatus(out uint state);
    [PreserveSig] int Enable([MarshalAs(UnmanagedType.Bool)] bool enable);
}
[StructLayout(LayoutKind.Sequential)]
internal struct WallpaperRect { public int Left, Top, Right, Bottom; }
