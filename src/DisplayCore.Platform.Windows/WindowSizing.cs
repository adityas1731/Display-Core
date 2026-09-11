using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DisplayCore.Platform.Windows;

public readonly record struct WindowPixelSize(int Width, int Height);

internal static class WindowSizePolicy
{
    internal const int MinimumWidthDips = 1100;
    internal const int MinimumHeightDips = 760;
    internal const int InitialWidthDips = 1120;
    internal const int InitialHeightDips = 820;
    private const uint DefaultDpi = 96;

    internal static WindowPixelSize MinimumPixels(uint dpi) =>
        Scale(MinimumWidthDips, MinimumHeightDips, dpi);

    internal static WindowPixelSize InitialPixels(uint dpi) =>
        Clamp(Scale(InitialWidthDips, InitialHeightDips, dpi), dpi);

    internal static WindowPixelSize Clamp(WindowPixelSize size, uint dpi)
    {
        var minimum = MinimumPixels(dpi);
        return new(Math.Max(size.Width, minimum.Width), Math.Max(size.Height, minimum.Height));
    }

    internal static WindowPixelSize Scale(int widthDips, int heightDips, uint dpi)
    {
        var effectiveDpi = dpi == 0 ? DefaultDpi : dpi;
        return new(
            checked((int)Math.Ceiling(widthDips * effectiveDpi / (double)DefaultDpi)),
            checked((int)Math.Ceiling(heightDips * effectiveDpi / (double)DefaultDpi)));
    }
}

/// <summary>Enforces the supported client shell size during native Windows resize tracking.</summary>
public sealed class WindowsWindowSizeGuard : IDisposable
{
    private const uint GetMinMaxInfoMessage = 0x0024;
    private const uint NonClientDestroyMessage = 0x0082;
    private const nuint SubclassId = 4;
    private readonly nint _window;
    private readonly SubclassProc _callback;
    private bool _attached;

    public WindowsWindowSizeGuard(nint window)
    {
        if (window == 0) throw new ArgumentException("A valid window handle is required.", nameof(window));
        _window = window;
        _callback = WindowProc;
        if (!SetWindowSubclass(window, _callback, SubclassId, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not enforce the DisplayCore minimum window size.");
        _attached = true;
    }

    public static WindowPixelSize RecommendedInitialSize(nint window) =>
        WindowSizePolicy.InitialPixels(CurrentDpi(window));

    private nint WindowProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        var result = DefSubclassProc(hwnd, message, wParam, lParam);
        if (message == GetMinMaxInfoMessage && lParam != 0)
        {
            var information = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            var minimum = WindowSizePolicy.MinimumPixels(CurrentDpi(hwnd));
            information.MinimumTrackSize = new Point(minimum.Width, minimum.Height);
            Marshal.StructureToPtr(information, lParam, false);
        }
        else if (message == NonClientDestroyMessage)
        {
            _attached = false;
        }
        return result;
    }

    public void Dispose()
    {
        if (_attached)
        {
            RemoveWindowSubclass(_window, _callback, SubclassId);
            _attached = false;
        }
    }

    private static uint CurrentDpi(nint window)
    {
        var dpi = GetDpiForWindow(window);
        return dpi == 0 ? 96u : dpi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;

        public Point(int x, int y)
        {
            X = x;
            Y = y;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point Reserved;
        public Point MaximumSize;
        public Point MaximumPosition;
        public Point MinimumTrackSize;
        public Point MaximumTrackSize;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
}
