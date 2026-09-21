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
    private const uint CommandProfiles = 103;
    private const uint CommandRestoreDisplays = 104;
    private const uint FirstProfileCommand = 1000;
    private readonly nint _window;
    private readonly nint _icon;
    private readonly SubclassProc _callback;
    private readonly ILogger<WindowsTrayIcon> _logger;
    private readonly object _gate = new();
    private TrayState _state = new([], false);
    private bool _attached;
    private bool _added;
    private bool _ownsIcon;
    private bool _disposed;
    private bool _menuOpen;
    private TrayMenuVisualSession? _activeMenuVisuals;

    public WindowsTrayIcon(nint window, ILogger<WindowsTrayIcon>? logger = null) : this(window, null, logger) { }

    public WindowsTrayIcon(nint window, string? iconPath, ILogger<WindowsTrayIcon>? logger = null)
    {
        _window = window;
        _logger = FailureIsolatedLogger.Wrap(logger);
        _callback = WindowProc;
        if (!SetWindowSubclass(window, _callback, SubclassId, 0))
            throw new InvalidOperationException("Could not subscribe to notification-area messages.");
        _attached = true;
        _icon = LoadTrayIcon(window, iconPath, out _ownsIcon);
        var data = CreateData(0x1 | 0x2 | 0x4); // NIF_MESSAGE | NIF_ICON | NIF_TIP
        if (!ShellNotifyIcon(0, ref data))
        {
            Detach();
            if (_ownsIcon && _icon != 0)
            {
                DestroyIcon(_icon);
                _ownsIcon = false;
            }
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not add the DisplayCore notification icon.");
        }
        _added = true;
        data.TimeoutOrVersion = 4; // NOTIFYICON_VERSION_4
        ShellNotifyIcon(4, ref data);
        _logger.LogInformation("DisplayCore notification-area icon initialized with {IconSource}.",
            _ownsIcon ? "the DisplayCore application icon" : "the system fallback icon");
    }

    public event EventHandler? OpenRequested;
    public event EventHandler? ExitRequested;
    public event EventHandler? StartupToggleRequested;
    public event EventHandler? RestoreDisplaysRequested;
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
        if (message == 0x0121 && wParam == 2 && _activeMenuVisuals is { } visuals) // WM_ENTERIDLE, MSGF_MENU
        {
            visuals.MatchNativeFrame(lParam);
            return 0;
        }
        if (_activeMenuVisuals?.TryHandle(message, lParam) == true) return 1;
        if (message == CallbackMessage)
        {
            var notification = unchecked((uint)lParam.ToInt64()) & 0xffff;
            _logger.LogDebug("Notification-area callback received: message=0x{TrayMessage:X}.", notification);
            if (notification is 0x0203 or 0x0400) OpenRequested?.Invoke(this, EventArgs.Empty); // double-click / NIN_SELECT
            else if (notification is 0x007b or 0x0205)
            {
                // TrackPopupMenu runs a nested message loop. A second tray callback
                // must not replace the visual session while a menu is still tracking.
                if (!_menuOpen)
                {
                    _menuOpen = true;
                    try { ShowMenu(); }
                    finally { _menuOpen = false; }
                }
            }
            return 0; // The notification was consumed; do not forward it to WinUI.
        }
        if (message == 0x0082) Dispose(); // WM_NCDESTROY
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private void ShowMenu()
    {
        TrayState state;
        lock (_gate) state = _state;
        var commands = new Dictionary<uint, Guid>();
        var selected = ShowPopupMenu((visuals, menu) =>
        {
            var profiles = CreatePopupMenu();
            if (profiles == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                visuals.Append(menu, CommandProfiles, "Profiles", TrayMenuItemKind.Command, submenu: profiles);
            }
            catch
            {
                DestroyMenu(profiles);
                throw;
            }
            // The parent owns the submenu. One visual session measures/draws both menus,
            // including while Windows tracks hover, keyboard navigation and screen edges.
            visuals.Apply(profiles);
            if (state.Profiles.Count == 0)
                visuals.Append(profiles, 0, "No saved profiles", TrayMenuItemKind.Command, enabled: false);
            for (var index = 0; index < state.Profiles.Count; index++)
            {
                var profile = state.Profiles[index];
                var command = FirstProfileCommand + (uint)index;
                commands[command] = profile.Id;
                visuals.Append(profiles, command, profile.Name, TrayMenuItemKind.Command,
                    enabled: !state.ProfileApplyBusy, isChecked: state.LastAppliedProfileId == profile.Id);
            }
            visuals.Append(menu, CommandRestoreDisplays, "Restore All Displays", TrayMenuItemKind.Command,
                enabled: !state.ProfileApplyBusy);
            visuals.Append(menu, CommandOpen, "Open DisplayCore", TrayMenuItemKind.Command);
            visuals.Append(menu, CommandStartup, "Start with Windows", TrayMenuItemKind.Command,
                isChecked: state.StartWithWindows);
            visuals.Append(menu, CommandExit, "Exit DisplayCore", TrayMenuItemKind.Command);
        });

        if (selected == CommandOpen) OpenRequested?.Invoke(this, EventArgs.Empty);
        else if (selected == CommandStartup) StartupToggleRequested?.Invoke(this, EventArgs.Empty);
        else if (selected == CommandRestoreDisplays) RestoreDisplaysRequested?.Invoke(this, EventArgs.Empty);
        else if (selected == CommandExit) ExitRequested?.Invoke(this, EventArgs.Empty);
        else if (commands.TryGetValue(selected, out var profileId)) ProfileRequested?.Invoke(this, new(profileId));
    }

    private uint ShowPopupMenu(Action<TrayMenuVisualSession, nint> populate)
    {
        var menu = CreatePopupMenu();
        if (menu == 0) return 0;
        using var visuals = new TrayMenuVisualSession(_window);
        _activeMenuVisuals = visuals;
        try
        {
            visuals.Apply(menu);
            populate(visuals, menu);
            SetForegroundWindow(_window);
            GetCursorPos(out var point);
            return TrackPopupMenuEx(menu, 0x0100 | 0x0002, point.X, point.Y, _window, 0);
        }
        finally
        {
            _activeMenuVisuals = null;
            DestroyMenu(menu);
            PostMessage(_window, 0, 0, 0); // Complete notification-area menu dismissal.
        }
    }

    private NotifyIconData CreateData(uint flags) => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(), Window = _window, Id = IconId,
        Flags = flags, CallbackMessage = CallbackMessage, Icon = _icon, Tip = "DisplayCore",
        Info = string.Empty, InfoTitle = string.Empty
    };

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
        if (_ownsIcon && _icon != 0)
        {
            DestroyIcon(_icon);
            _ownsIcon = false;
        }
    }

    private static nint LoadTrayIcon(nint window, string? iconPath, out bool ownsIcon)
    {
        ownsIcon = false;
        if (!string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath))
        {
            var dpi = GetDpiForWindow(window);
            if (dpi == 0) dpi = 96;
            var size = Math.Max(16, (int)Math.Round(16 * dpi / 96d));
            var icon = LoadImage(0, Path.GetFullPath(iconPath), 1, size, size, 0x10); // IMAGE_ICON, LR_LOADFROMFILE
            if (icon != 0)
            {
                ownsIcon = true;
                return icon;
            }
        }
        return LoadIcon(0, (nint)32512); // IDI_APPLICATION; shared fallback.
    }

    private void Detach()
    {
        if (!_attached) return;
        RemoveWindowSubclass(_window, _callback, SubclassId);
        _attached = false;
    }

    private enum TrayMenuItemKind { Command }

    private sealed class TrayMenuVisualSession : IDisposable
    {
        private const uint WmMeasureItem = 0x002c;
        private const uint WmDrawItem = 0x002b;
        private const uint OdtMenu = 1;
        private const uint OdsSelected = 0x0001;
        private const uint OdsDisabled = 0x0004;
        private const uint OdsHotlight = 0x0040;
        private const uint MfOwnerDraw = 0x00000100;
        private const uint MfPopup = 0x00000010;
        private const uint MfDisabled = 0x00000002;
        private const uint MfGrayed = 0x00000001;
        private const uint MfDefault = 0x00001000;
        private const uint MimBackground = 0x00000002;
        private const int DtSingleLine = 0x00000020;
        private const int DtVCenter = 0x00000004;
        private const int DtEndEllipsis = 0x00008000;
        private const int DtNoPrefix = 0x00000800;
        private readonly Dictionary<nuint, TrayMenuVisual> _items = [];
        private readonly HashSet<nint> _menuWindows = [];
        private readonly SubclassProc _frameCallback;
        private readonly uint _dpi;
        private readonly nint _backgroundBrush;
        private readonly nint _hoverBrush;
        private readonly nint _accentPen;
        private readonly nint _regularFont;
        private readonly nint _mediumFont;
        private readonly uint _textColor;
        private readonly uint _mutedColor;
        private nuint _nextToken = 1;

        public TrayMenuVisualSession(nint window)
        {
            _frameCallback = MenuFrameProc;
            _dpi = GetDpiForWindow(window);
            if (_dpi == 0) _dpi = 96;
            var dark = UsesDarkSystemTheme();
            _textColor = dark ? Rgb(239, 238, 234) : Rgb(38, 37, 34);
            _mutedColor = dark ? Rgb(158, 156, 150) : Rgb(112, 109, 103);
            var background = dark ? Rgb(42, 42, 42) : Rgb(248, 247, 244);
            var hover = dark ? Rgb(62, 62, 62) : Rgb(232, 230, 225);
            var accent = _textColor;
            _backgroundBrush = CreateSolidBrush(background);
            _hoverBrush = CreateSolidBrush(hover);
            _accentPen = CreatePen(0, Scale(2), accent);
            _regularFont = CreateMenuFont(400);
            _mediumFont = CreateMenuFont(600);
        }

        public void MatchNativeFrame(nint window)
        {
            if (window == 0) return;
            if (!_menuWindows.Contains(window))
            {
                if (!SetWindowSubclass(window, _frameCallback, SubclassId, 0)) return;
                _menuWindows.Add(window);
            }
            PaintNativeFrame(window);
        }

        private nint MenuFrameProc(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
        {
            if (message == 0x0082) // WM_NCDESTROY: never retain a recycled popup HWND.
            {
                RemoveWindowSubclass(window, _frameCallback, SubclassId);
                _menuWindows.Remove(window);
                return DefSubclassProc(window, message, wParam, lParam);
            }
            var result = DefSubclassProc(window, message, wParam, lParam);
            if (message is 0x0085 or 0x0086 or 0x000f) // Native frame / activation / client repaint.
                PaintNativeFrame(window);
            return result;
        }

        private void PaintNativeFrame(nint window)
        {
            if (!GetWindowRect(window, out var bounds)) return;
            var dc = GetWindowDC(window);
            if (dc == 0) return;
            try
            {
                var frame = new Rect { Right = bounds.Right - bounds.Left, Bottom = bounds.Bottom - bounds.Top };
                // Recolour only Windows' one-pixel outline. Keep native menu geometry,
                // submenu tracking, hit testing and the row hover fill untouched.
                FrameRect(dc, ref frame, _backgroundBrush);
            }
            finally { ReleaseDC(window, dc); }
        }

        public void Apply(nint menu)
        {
            var info = new MenuInfo
            {
                Size = (uint)Marshal.SizeOf<MenuInfo>(),
                Mask = MimBackground,
                Background = _backgroundBrush
            };
            SetMenuInfo(menu, ref info);
        }

        public void Append(nint menu, uint command, string text, TrayMenuItemKind kind,
            bool enabled = true, bool isChecked = false, bool isDefault = false,
            nint submenu = 0, int widthDip = 154)
        {
            var token = _nextToken++;
            _items[token] = new(text, kind, enabled, isChecked, isDefault, submenu != 0, widthDip);
            var flags = MfOwnerDraw
                | (submenu != 0 ? MfPopup : 0)
                | (enabled ? 0u : MfDisabled | MfGrayed)
                | (isDefault ? MfDefault : 0);
            var item = submenu != 0 ? unchecked((nuint)submenu) : command;
            if (!AppendMenu(menu, flags, item, unchecked((nint)token)))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create the DisplayCore tray menu.");
        }

        public bool TryHandle(uint message, nint parameter)
        {
            if (message == WmMeasureItem)
            {
                var measure = Marshal.PtrToStructure<MeasureItem>(parameter);
                if (measure.ControlType != OdtMenu || !_items.TryGetValue(measure.ItemData, out var visual))
                    return false;
                measure.ItemWidth = (uint)Scale(visual.WidthDip);
                measure.ItemHeight = (uint)Scale(29);
                Marshal.StructureToPtr(measure, parameter, false);
                return true;
            }
            if (message != WmDrawItem) return false;
            var draw = Marshal.PtrToStructure<DrawItem>(parameter);
            if (draw.ControlType != OdtMenu || !_items.TryGetValue(draw.ItemData, out var item))
                return false;
            Draw(draw, item);
            return true;
        }

        private void Draw(DrawItem draw, TrayMenuVisual item)
        {
            var selected = item.Enabled && (draw.ItemState & (OdsSelected | OdsHotlight)) != 0;
            FillRect(draw.DeviceContext, ref draw.Bounds, selected ? _hoverBrush : _backgroundBrush);
            SetBkMode(draw.DeviceContext, 1);
            var disabled = !item.Enabled || (draw.ItemState & OdsDisabled) != 0;
            SetTextColor(draw.DeviceContext, disabled ? _mutedColor : _textColor);
            var oldFont = SelectObject(draw.DeviceContext,
                item.IsDefault ? _mediumFont : _regularFont);
            var textBounds = draw.Bounds;
            textBounds.Left += Scale(28);
            textBounds.Right -= Scale(item.HasSubmenu ? 24 : 10);
            DrawText(draw.DeviceContext, item.Text, item.Text.Length, ref textBounds,
                DtSingleLine | DtVCenter | DtEndEllipsis | DtNoPrefix);
            SelectObject(draw.DeviceContext, oldFont);

            if (item.IsChecked) DrawCheck(draw.DeviceContext, draw.Bounds);
        }

        private void DrawCheck(nint deviceContext, Rect bounds)
        {
            var oldPen = SelectObject(deviceContext, _accentPen);
            var x = bounds.Left + Scale(10);
            var y = (bounds.Top + bounds.Bottom) / 2;
            MoveToEx(deviceContext, x, y, 0);
            LineTo(deviceContext, x + Scale(4), y + Scale(4));
            LineTo(deviceContext, x + Scale(11), y - Scale(4));
            SelectObject(deviceContext, oldPen);
        }

        private nint CreateMenuFont(int weight) => CreateFont(
            -MulDiv(9, (int)_dpi, 72), 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 5, 0,
            "Segoe UI Variable Text");

        private int Scale(int value) => MulDiv(value, (int)_dpi, 96);

        private static bool UsesDarkSystemTheme()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
            }
            catch { return false; }
        }

        private static uint Rgb(byte red, byte green, byte blue) =>
            red | ((uint)green << 8) | ((uint)blue << 16);

        public void Dispose()
        {
            foreach (var window in _menuWindows)
                RemoveWindowSubclass(window, _frameCallback, SubclassId);
            _menuWindows.Clear();
            foreach (var handle in new[]
                     {
                         _backgroundBrush, _hoverBrush, _accentPen,
                         _regularFont, _mediumFont
                     })
                if (handle != 0) DeleteObject(handle);
        }

        private sealed record TrayMenuVisual(string Text, TrayMenuItemKind Kind, bool Enabled,
            bool IsChecked, bool IsDefault, bool HasSubmenu, int WidthDip);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public Point(int x, int y) { X = x; Y = y; }
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MeasureItem
    {
        public uint ControlType;
        public uint ControlId;
        public uint ItemId;
        public uint ItemWidth;
        public uint ItemHeight;
        public nuint ItemData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DrawItem
    {
        public uint ControlType;
        public uint ControlId;
        public uint ItemId;
        public uint ItemAction;
        public uint ItemState;
        public nint ItemWindow;
        public nint DeviceContext;
        public Rect Bounds;
        public nuint ItemData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MenuInfo
    {
        public uint Size;
        public uint Mask;
        public uint Style;
        public uint MaxHeight;
        public nint Background;
        public nuint ContextHelpId;
        public nuint MenuData;
    }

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
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "LoadImageW", SetLastError = true)]
    private static extern nint LoadImage(nint instance, string name, uint type, int width, int height, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "AppendMenuW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenu(nint menu, uint flags, nuint item, nint itemData);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMenuInfo(nint menu, ref MenuInfo info);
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
    private static extern bool PostMessage(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);
    [DllImport("gdi32.dll")]
    private static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")]
    private static extern nint CreatePen(int style, int width, uint color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFontW")]
    private static extern nint CreateFont(int height, int width, int escapement, int orientation, int weight,
        uint italic, uint underline, uint strikeOut, uint charSet, uint outputPrecision, uint clipPrecision,
        uint quality, uint pitchAndFamily, string faceName);
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint handle);
    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint deviceContext, nint value);
    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(nint deviceContext, int mode);
    [DllImport("gdi32.dll")]
    private static extern uint SetTextColor(nint deviceContext, uint color);
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveToEx(nint deviceContext, int x, int y, nint previousPoint);
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LineTo(nint deviceContext, int x, int y);
    [DllImport("user32.dll")]
    private static extern int FillRect(nint deviceContext, ref Rect rectangle, nint brush);
    [DllImport("user32.dll")]
    private static extern int FrameRect(nint deviceContext, ref Rect rectangle, nint brush);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Rect rectangle);
    [DllImport("user32.dll")]
    private static extern nint GetWindowDC(nint window);
    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint window, nint deviceContext);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "DrawTextW")]
    private static extern int DrawText(nint deviceContext, string text, int length, ref Rect rectangle, int format);
    [DllImport("kernel32.dll")]
    private static extern int MulDiv(int number, int numerator, int denominator);
    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
}
