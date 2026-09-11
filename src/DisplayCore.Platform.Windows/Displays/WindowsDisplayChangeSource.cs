using System.Runtime.InteropServices;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Diagnostics;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Platform.Windows.Displays;

/// <summary>Attach and dispose on the HWND's UI thread. Owns no window or message pump.</summary>
public sealed class WindowsDisplayChangeSource : IDisplayChangeSource, IDisplayConnectionChangeSource
{
    private readonly nint _window;
    private readonly SubclassProc _callback;
    private readonly ILogger<WindowsDisplayChangeSource> _logger;
    private bool _attached;

    public WindowsDisplayChangeSource(nint window, ILogger<WindowsDisplayChangeSource>? logger = null)
    {
        _window = window;
        _logger = FailureIsolatedLogger.Wrap(logger);
        _callback = WindowProc;
        if (!SetWindowSubclass(window, _callback, 1, 0))
            throw new DisplayDiscoveryException("Could not subscribe to Windows display-change messages.");
        _attached = true;
    }

    public event EventHandler? Changed;
    public event EventHandler? ConnectionChanged;

    private nint WindowProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        // WM_DISPLAYCHANGE; WM_DEVICECHANGE with DEVNODES_CHANGED / arrival / removal.
        var setting = message == 0x001a && lParam != 0 ? Marshal.PtrToStringUni(lParam) : null;
        if (IsRelevantMessage(message, wParam, setting))
        {
            _logger.LogDebug("Relevant Windows display notification received: message=0x{Message:X}; wParam=0x{WParam:X}.",
                message, wParam);
            if (IsConnectionMessage(message, wParam))
                ConnectionChanged?.Invoke(this, EventArgs.Empty);
            Changed?.Invoke(this, EventArgs.Empty);
        }
        if (message == 0x0082) Dispose(); // WM_NCDESTROY
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    internal static bool IsRelevantMessage(uint message, nuint wParam, string? setting) =>
        message == 0x007e
        || (message == 0x0219 && wParam is 7 or 0x8000 or 0x8004)
        || (message == 0x0218 && wParam is 6 or 7 or 0x12)
        || (message == 0x001a && (wParam == 20
            || string.Equals(setting, "Control Panel\\Desktop", StringComparison.OrdinalIgnoreCase)));

    internal static bool IsConnectionMessage(uint message, nuint wParam) =>
        message == 0x007e
        || (message == 0x0219 && wParam is 7 or 0x8000 or 0x8004)
        || (message == 0x0218 && wParam is 6 or 7 or 0x12);

    public void Dispose()
    {
        if (!_attached) return;
        RemoveWindowSubclass(_window, _callback, 1);
        _attached = false;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProc callback, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc callback, nuint id);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);
}
