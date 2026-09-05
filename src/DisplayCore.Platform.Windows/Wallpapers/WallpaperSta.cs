using System.Runtime.InteropServices;
using DisplayCore.Application.Wallpapers;

namespace DisplayCore.Platform.Windows.Wallpapers;

/// <summary>One bounded batch per STA: initialize, invoke synchronous COM, release RCW, uninitialize on that same thread.</summary>
internal static class WallpaperSta
{
    internal static Task<T> RunAsync<T>(Func<T> action, CancellationToken cancellationToken = default)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var initialized = false;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                Marshal.ThrowExceptionForHR(CoInitializeEx(0, 2)); // COINIT_APARTMENTTHREADED
                initialized = true;
                completion.SetResult(action());
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { completion.SetCanceled(cancellationToken); }
            catch (Exception exception) when (exception is COMException or PlatformNotSupportedException)
            { completion.SetException(new WallpaperException("Wallpaper COM apartment initialization failed: " + exception.Message, exception)); }
            catch (Exception exception) { completion.SetException(exception); }
            finally { if (initialized) CoUninitialize(); }
        }) { IsBackground = true, Name = "DisplayCore wallpaper STA" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    internal static T WithDesktop<T>(Func<IDesktopWallpaper, T> action)
    {
        object? instance = null;
        try
        {
            instance = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"), throwOnError: true)!);
            return action((IDesktopWallpaper)instance!);
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException or TypeLoadException or PlatformNotSupportedException)
        { throw new WallpaperException($"IDesktopWallpaper failed (0x{exception.HResult:X8}): {exception.Message}", exception); }
        finally { if (instance is not null && Marshal.IsComObject(instance)) Marshal.FinalReleaseComObject(instance); }
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
}
