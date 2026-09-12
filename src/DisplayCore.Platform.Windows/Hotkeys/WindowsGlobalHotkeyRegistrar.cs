using System.ComponentModel;
using System.Runtime.InteropServices;
using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Hotkeys;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Platform.Windows.Hotkeys;

public sealed class WindowsGlobalHotkeyRegistrar : IGlobalHotkeyRegistrar
{
    private const uint HotkeyMessage = 0x0312;
    private const uint NoRepeat = 0x4000;
    private const nuint SubclassId = 3;
    private readonly nint _window;
    private readonly SubclassProc _callback;
    private readonly Dictionary<int, ProfileHotkeyBinding> _registrations = [];
    private readonly ILogger<WindowsGlobalHotkeyRegistrar> _logger;
    private int _nextId = 1;
    private bool _attached;
    private bool _disposed;

    public WindowsGlobalHotkeyRegistrar(nint window, ILogger<WindowsGlobalHotkeyRegistrar>? logger = null)
    {
        _window = window;
        _logger = FailureIsolatedLogger.Wrap(logger);
        _callback = WindowProc;
        if (!SetWindowSubclass(window, _callback, SubclassId, 0))
            throw new HotkeyConfigurationException("Could not subscribe to Windows hotkey messages.");
        _attached = true;
    }

    public event EventHandler<ProfileHotkeyEventArgs>? Pressed;

    public HotkeyRegistrationResult Register(ProfileHotkeyBinding binding)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var same = _registrations.FirstOrDefault(pair => pair.Value.Id == binding.Id
            && pair.Value.Modifiers == binding.Modifiers && pair.Value.VirtualKey == binding.VirtualKey);
        if (same.Key != 0) { _registrations[same.Key] = binding; return new(true); }
        var id = _nextId++;
        if (!RegisterHotKey(_window, id, (uint)binding.Modifiers | NoRepeat, binding.VirtualKey))
        {
            var error = Marshal.GetLastWin32Error();
            return new(false, "Windows rejected the hotkey: "
                + new Win32Exception(error).Message + ".",
                error == 1409 ? NativeHotkeyFailureKind.ExternalConflict
                    : NativeHotkeyFailureKind.RegistrationFailure);
        }
        _registrations.Add(id, binding);
        _logger.LogDebug("Global hotkey registered for action {Action}.", binding.Action);
        return new(true);
    }

    public void Clear()
    {
        foreach (var (id, binding) in _registrations)
        {
            UnregisterHotKey(_window, id);
            _logger.LogDebug("Global hotkey unregistered for action {Action}.", binding.Action);
        }
        _registrations.Clear();
        _nextId = 1;
    }

    public void Unregister(ProfileHotkeyBinding binding)
    {
        foreach (var pair in _registrations.Where(pair => pair.Value == binding).ToArray())
        { UnregisterHotKey(_window, pair.Key); _registrations.Remove(pair.Key); }
    }

    private nint WindowProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == HotkeyMessage && _registrations.TryGetValue(checked((int)wParam), out var binding))
        {
            _logger.LogDebug("Native WM_HOTKEY received for registration {RegistrationId}.", wParam);
            Pressed?.Invoke(this, new(binding.Id));
        }
        if (message == 0x0082) Detach();
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Clear();
        Detach();
    }

    private void Detach()
    {
        if (!_attached) return;
        RemoveWindowSubclass(_window, _callback, SubclassId);
        _attached = false;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint window, int id);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
}
