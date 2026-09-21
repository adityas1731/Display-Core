using System.ComponentModel;
using System.Runtime.InteropServices;
using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Displays;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace DisplayCore.Platform.Windows.Wallpapers;

/// <summary>
/// Observes the shell's wallpaper-kind registry key with RegNotifyChangeKeyValue. Windows does not
/// consistently broadcast WM_SETTINGCHANGE when moving between Spotlight and Picture, so the HWND
/// notification source alone cannot reliably observe that transition. This source is event-driven
/// and keeps no polling timer.
/// </summary>
public sealed class WindowsWallpaperSettingChangeSource : IDisplayChangeSource
{
    private const string WallpapersKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers";
    private const uint NotifyLastSet = 0x00000004;
    private readonly object _gate = new();
    private readonly RegistryKey _key;
    private readonly AutoResetEvent _signal = new(false);
    private readonly ILogger<WindowsWallpaperSettingChangeSource> _logger;
    private RegisteredWaitHandle? _wait;
    private bool _disposed;

    public WindowsWallpaperSettingChangeSource(ILogger<WindowsWallpaperSettingChangeSource>? logger = null)
    {
        _logger = FailureIsolatedLogger.Wrap(logger);
        _key = Registry.CurrentUser.OpenSubKey(WallpapersKey, writable: false)
            ?? throw new DisplayDiscoveryException("Windows wallpaper-setting notifications are unavailable.");
        try { Arm(); }
        catch
        {
            _key.Dispose();
            _signal.Dispose();
            throw;
        }
    }

    public event EventHandler? Changed;

    private void Arm()
    {
        var result = RegNotifyChangeKeyValue(_key.Handle, false, NotifyLastSet,
            _signal.SafeWaitHandle, true);
        if (result != 0)
            throw new DisplayDiscoveryException(
                $"Windows wallpaper-setting notifications could not be registered: {new Win32Exception(result).Message} (Windows error {result}).");
        _wait = ThreadPool.RegisterWaitForSingleObject(_signal, OnSignaled, null,
            Timeout.InfiniteTimeSpan, executeOnlyOnce: true);
    }

    private void OnSignaled(object? state, bool timedOut)
    {
        EventHandler? changed;
        lock (_gate)
        {
            if (_disposed) return;
            _wait = null;
            try { Arm(); }
            catch (Exception exception)
            {
                _logger.LogWarning(exception,
                    "Windows wallpaper-setting notifications could not be re-armed.");
                return;
            }
            changed = Changed;
        }
        _logger.LogDebug("Windows wallpaper BackgroundType registry change received.");
        changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _wait?.Unregister(null);
            _wait = null;
            _key.Dispose();
            _signal.Dispose();
        }
    }

    [DllImport("advapi32.dll")]
    private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle hKey,
        [MarshalAs(UnmanagedType.Bool)] bool watchSubtree, uint notifyFilter,
        SafeWaitHandle eventHandle, [MarshalAs(UnmanagedType.Bool)] bool asynchronous);
}
