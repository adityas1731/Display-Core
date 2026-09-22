using System.Runtime.InteropServices;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Platform.Windows.Wallpapers;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class WindowsWallpaperModeTests
{
    [TestMethod]
    public void Slideshow_passive_restore_remains_non_mutating()
    {
        var api = new WallpaperApi { Status = 3, Position = WallpaperPosition.Fill };
        var mode = WindowsWallpaperProvider.ReadMode(api);

        Assert.AreEqual(WindowsWallpaperProvider.WallpaperNativeState.Slideshow, mode.State);
        Assert.AreEqual(0, api.SetCalls);
        Assert.IsFalse(mode.CanManage);
    }

    [TestMethod]
    public void Slideshow_explicit_apply_sets_static_wallpaper_and_verifies_native_readback()
    {
        var api = new WallpaperApi { Status = 3, Position = WallpaperPosition.Fill, StopSlideshowOnSet = true };
        var mode = WindowsWallpaperProvider.ReadMode(api);

        WindowsWallpaperProvider.ApplyAndVerify(api, mode, "monitor", @"C:\old.jpg", @"C:\new.jpg");

        Assert.AreEqual(1, api.SetCalls);
        Assert.AreEqual(@"C:\new.jpg", api.Wallpaper);
        Assert.AreEqual(1u, api.Status);
        Assert.AreEqual(1, api.GetWallpaperCalls);
    }

    [TestMethod]
    public void Explicit_apply_rejects_remote_and_span_states_without_mutation()
    {
        foreach (var api in new[]
                 {
                     new WallpaperApi { Status = 5, Position = WallpaperPosition.Fill },
                     new WallpaperApi { Status = 1, Position = WallpaperPosition.Span },
                     new WallpaperApi { Status = 0, Position = WallpaperPosition.Fill }
                 })
        {
            var mode = WindowsWallpaperProvider.ReadMode(api);
            Assert.ThrowsException<WallpaperModeException>(() =>
                WindowsWallpaperProvider.ApplyAndVerify(api, mode, "monitor", null, @"C:\new.jpg",
                    cancellationToken: default));
            Assert.AreEqual(0, api.SetCalls);
        }
    }

    [TestMethod]
    public void Explicit_apply_requires_static_mode_and_matching_readback_after_set()
    {
        var stillSlideshow = new WallpaperApi { Status = 3, Position = WallpaperPosition.Fill };
        var modeFailure = Assert.ThrowsException<WallpaperModeException>(() =>
            WindowsWallpaperProvider.ApplyAndVerify(stillSlideshow,
                WindowsWallpaperProvider.ReadMode(stillSlideshow), "monitor", null, @"C:\new.jpg"));
        Assert.AreEqual(WallpaperDesktopState.Slideshow, modeFailure.DesktopState);

        var mismatch = new WallpaperApi
        {
            Status = 3, Position = WallpaperPosition.Fill, StopSlideshowOnSet = true,
            ReadbackOverride = @"C:\different.jpg"
        };
        Assert.ThrowsException<WallpaperException>(() => WindowsWallpaperProvider.ApplyAndVerify(mismatch,
            WindowsWallpaperProvider.ReadMode(mismatch), "monitor", null, @"C:\new.jpg"));
    }

    [TestMethod]
    public void Spotlight_shell_kind_is_detected_and_remains_non_mutating()
    {
        var api = new WallpaperApi { Status = 1, Position = WallpaperPosition.Fill };

        var mode = WindowsWallpaperProvider.ReadMode(api, backgroundType: 3);

        Assert.AreEqual(WindowsWallpaperProvider.WallpaperNativeState.Spotlight, mode.State);
        Assert.AreEqual(WallpaperDesktopState.Spotlight, mode.DesktopState);
        Assert.IsFalse(mode.CanManage);
        Assert.AreEqual(0, api.SetCalls);
        StringAssert.Contains(mode.Description, "shell background kind=Spotlight");

        Assert.ThrowsException<WallpaperModeException>(() =>
            WindowsWallpaperProvider.ApplyAndVerify(api, mode, "monitor", @"C:\old.jpg", @"C:\new.jpg"));
        Assert.AreEqual(0, api.SetCalls);
    }

    [TestMethod]
    public void Unchanged_explicit_picture_verifies_without_native_mutation()
    {
        var api = new WallpaperApi { Status = 1, Position = WallpaperPosition.Fill };
        var mode = WindowsWallpaperProvider.ReadMode(api, backgroundType: 0);

        var result = WindowsWallpaperProvider.ApplyAndVerify(api, mode, "monitor", @"C:\old.jpg", @"C:\old.jpg");

        Assert.IsFalse(result.Performed);
        Assert.AreEqual(0, api.SetCalls);
        Assert.AreEqual(1, api.GetWallpaperCalls);
    }

    [TestMethod]
    public void Mode_diagnostics_name_the_actual_unsupported_state()
    {
        var mode = WindowsWallpaperProvider.ReadMode(
            new WallpaperApi { Status = 3, Position = WallpaperPosition.Fill });

        StringAssert.Contains(mode.Description, "state=Slideshow");
        StringAssert.Contains(mode.Warning!, "position=Fill");
        StringAssert.Contains(mode.Warning!, "slideshow flags=0x3");
    }

    private sealed class WallpaperApi : IDesktopWallpaperApi
    {
        public uint Status { get; set; } = 1;
        public WallpaperPosition Position { get; init; } = WallpaperPosition.Fill;
        public bool StopSlideshowOnSet { get; init; }
        public string Wallpaper { get; private set; } = @"C:\old.jpg";
        public string? ReadbackOverride { get; init; }
        public int SetCalls { get; private set; }
        public int GetWallpaperCalls { get; private set; }

        public int SetWallpaper(string monitorId, string wallpaper)
        {
            SetCalls++;
            Wallpaper = wallpaper;
            if (StopSlideshowOnSet) Status = 1;
            return 0;
        }

        public int GetWallpaper(string monitorId, out nint wallpaper)
        {
            GetWallpaperCalls++;
            wallpaper = Marshal.StringToCoTaskMemUni(ReadbackOverride ?? Wallpaper);
            return 0;
        }

        public int GetMonitorDevicePathAt(uint index, out nint monitorId) { monitorId = 0; return 0; }
        public int GetMonitorDevicePathCount(out uint count) { count = 0; return 0; }
        public int GetMonitorRECT(string monitorId, out WallpaperRect rectangle) { rectangle = default; return 0; }
        public int GetBackgroundColor(out uint color) { color = 0; return 0; }
        public int GetPosition(out WallpaperPosition position) { position = Position; return 0; }
        public int GetStatus(out uint state) { state = Status; return 0; }
    }
}
