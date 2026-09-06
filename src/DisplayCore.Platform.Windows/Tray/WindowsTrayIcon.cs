using System.ComponentModel;
using System.Runtime.InteropServices;
using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Tray;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Platform.Windows.Tray;

public sealed class WindowsTrayIcon : ITrayIcon
{
    private const uint CallbackMessage = 0x8000 + 41;
    private const nuint SubclassId = 2;
    private const uint IconId = 1;
    private const uint CommandOpen = 100;
    private const uint CommandStartup = 101;
    private const uint CommandExit = 102;
    private const uint FirstProfileCommand = 1000;
    private readonly nint _window;
    private readonly nint _icon;
    private readonly SubclassProc _callback;
    private readonly ILogger<WindowsTrayIcon> _logger;
    private readonly object _gate = new();
    private TrayState _state = new([], false);
    private bool _attached;
    private bool _added;
    private bool _disposed;

    public WindowsTrayIcon(nint window, ILogger<WindowsTrayIcon>? logger = null)
    {
        _window = window;
        _logger = FailureIsolatedLogger.Wrap(logger);
        _callback = WindowProc;
        if (!SetWindowSubclass(window, _callback, SubclassId, 0))
            throw new InvalidOperationException("Could not subscribe to notification-area messages.");
        _attached = true;
        _icon = LoadIcon(0, (nint)32512); // IDI_APPLICATION; shared system icon.
        var data = CreateData(0x1 | 0x2 | 0x4); // NIF_MESSAGE | NIF_ICON | NIF_TIP
        if (!ShellNotifyIcon(0, ref data))
        {
            Detach();
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not add the DisplayCore notification icon.");
        }
        _added = true;
        data.TimeoutOrVersion = 4; // NOTIFYICON_VERSION_4
        ShellNotifyIcon(4, ref data);
        _logger.LogInformation("DisplayCore notification-area icon initialized.");
    }

    public event EventHandler? OpenRequested;
    public event EventHandler? ExitRequested;
    public event EventHandler? StartupToggleRequested;
    public event EventHandler<TrayProfileEventArgs>? ProfileRequested;

    public void Update(TrayState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_gate) _state = state;
    }

    public void ShowNotification(string title, string message, UserNotificationSeverity severity)
    {
        if (_disposed) return;
        var data = CreateData(0x10); // NIF_INFO
        data.InfoTitle = Truncate(title, 63);
        data.Info = Truncate(message, 255);
        data.InfoFlags = severity switch
        {
            UserNotificationSeverity.Error => 3u,
            UserNotificationSeverity.Warning => 2u,
            _ => 1u
        };
        ShellNotifyIcon(1, ref data); // NIM_MODIFY
    }

    private nint WindowProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == CallbackMessage)
        {
            var notification = unchecked((uint)lParam.ToInt64()) & 0xffff;
            _logger.LogDebug("Notification-area callback received: message=0x{TrayMessage:X}.", notification);
            if (notification is 0x0203 or 0x0400) OpenRequested?.Invoke(this, EventArgs.Empty); // double-click / NIN_SELECT
            else if (notification is 0x007b or 0x0205) ShowMenu(); // WM_CONTEXTMENU / right-button-up
        }
        if (message == 0x0082) Dispose(); // WM_NCDESTROY
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private void ShowMenu()
    {
        TrayState state;
        lock (_gate) state = _state;
        var menu = CreatePopupMenu();
        var profiles = CreatePopupMenu();
        if (menu == 0 || profiles == 0)
        {
            if (profiles != 0) DestroyMenu(profiles);
            if (menu != 0) DestroyMenu(menu);
            return;
        }
        var commands = new Dictionary<uint, Guid>();
        try
        {
            AppendMenu(menu, 0x0000 | 0x0002, 0, "DisplayCore"); // MF_STRING | MF_DISABLED
            AppendMenu(menu, 0x0800, 0, null); // MF_SEPARATOR
            if (state.Profiles.Count == 0)
                AppendMenu(profiles, 0x0000 | 0x0002, 0, "No saved profiles");
            else
            {
                for (var index = 0; index < state.Profiles.Count; index++)
                {
                    var profile = state.Profiles[index];
                    var command = FirstProfileCommand + (uint)index;
                    commands[command] = profile.Id;
                    var flags = state.ProfileApplyBusy ? 0x0001u : 0u; // MF_GRAYED
                    if (state.LastAppliedProfileId == profile.Id) flags |= 0x0008; // MF_CHECKED
                    var text = Escape(profile.Name) + (state.LastAppliedProfileId == profile.Id ? " (last applied)" : "");
                    AppendMenu(profiles, flags, command, text);
                }
            }
            AppendMenu(menu, 0x0010, unchecked((nuint)profiles), "Profiles"); // MF_POPUP
            AppendMenu(menu, 0x0800, 0, null);
            AppendMenu(menu, 0, CommandOpen, "Open DisplayCore");
            AppendMenu(menu, state.StartWithWindows ? 0x0008u : 0u, CommandStartup, "Start with Windows");
            AppendMenu(menu, 0x0800, 0, null);
            AppendMenu(menu, 0, CommandExit, "Exit DisplayCore");
            SetMenuDefaultItem(menu, CommandOpen, false);
            SetForegroundWindow(_window);
            GetCursorPos(out var point);
            var selected = TrackPopupMenuEx(menu, 0x0100 | 0x0002, point.X, point.Y, _window, 0);
            if (selected == CommandOpen) OpenRequested?.Invoke(this, EventArgs.Empty);
            else if (selected == CommandStartup) StartupToggleRequested?.Invoke(this, EventArgs.Empty);
            else if (selected == CommandExit) ExitRequested?.Invoke(this, EventArgs.Empty);
            else if (commands.TryGetValue(selected, out var profileId))
                ProfileRequested?.Invoke(this, new(profileId));
        }
        finally
        {
            // Destroying the parent destroys its submenu.
            DestroyMenu(menu);
        }
    }

    private NotifyIconData CreateData(uint flags) => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(), Window = _window, Id = IconId,
        Flags = flags, CallbackMessage = CallbackMessage, Icon = _icon, Tip = "DisplayCore",
        Info = string.Empty, InfoTitle = string.Empty
    };

    private static string Escape(string value) => value.Replace("&", "&&", StringComparison.Ordinal);
    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_added)
        {
            var data = CreateData(0);
            ShellNotifyIcon(2, ref data); // NIM_DELETE
            _added = false;
        }
        Detach();
    }

    private void Detach()
    {
        if (!_attached) return;
        RemoveWindowSubclass(_window, _callback, SubclassId);
        _attached = false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid ItemGuid;
        public nint BalloonIcon;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellNotifyIcon(uint message, ref NotifyIconData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "LoadIconW")]
    private static extern nint LoadIcon(nint instance, nint iconName);
    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "AppendMenuW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenu(nint menu, uint flags, nuint item, string? text);
    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint parameters);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMenuDefaultItem(nint menu, uint item, [MarshalAs(UnmanagedType.Bool)] bool byPosition);
    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
}
