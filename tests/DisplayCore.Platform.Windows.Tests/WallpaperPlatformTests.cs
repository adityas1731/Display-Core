using DisplayCore.Application.Displays;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Wallpapers;
using DisplayCore.Platform.Windows.Persistence;
using DisplayCore.Platform.Windows.Wallpapers;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class WallpaperPlatformTests
{
    private string _directory = null!;
    private string FilePath => Path.Combine(_directory, "wallpapers.json");
    [TestInitialize] public void Initialize() => _directory = Directory.CreateTempSubdirectory("DisplayCore-wallpaper-tests-").FullName;
    [TestCleanup] public void Cleanup() => Directory.Delete(_directory, recursive: true);
    private static WallpaperAssignment Assignment() => new(DisplayIdentity.Create(), @"C:\wallpapers\image.jpg", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null);

    [TestMethod]
    public async Task Store_reload_atomic_replace_and_backup_preserve_physical_id()
    {
        var assignment = Assignment();
        await using (var session = await new JsonWallpaperStore(FilePath).OpenAsync()) await session.SaveAsync([assignment]);
        await using (var session = await new JsonWallpaperStore(FilePath).OpenAsync())
        {
            Assert.AreEqual(assignment, session.Assignments.Single());
            await session.SaveAsync([assignment with { Path = @"C:\wallpapers\new.jpg" }]);
        }
        await using var backup = await new JsonWallpaperStore(FilePath + ".bak").OpenAsync();
        Assert.AreEqual(assignment, backup.Assignments.Single());
        Assert.AreEqual(0, Directory.GetFiles(_directory, "*.tmp").Length);
    }

    [DataTestMethod]
    [DataRow("broken")]
    [DataRow("{\"SchemaVersion\":99,\"Assignments\":[]}")]
    [DataRow("{\"SchemaVersion\":1,\"Assignments\":[null]}")]
    [DataRow("{\"SchemaVersion\":1,\"Assignments\":null}")]
    public async Task Corrupt_or_future_registry_is_preserved(string contents)
    {
        await File.WriteAllTextAsync(FilePath, contents);
        await Assert.ThrowsExceptionAsync<WallpaperException>(async () => { await using var session = await new JsonWallpaperStore(FilePath).OpenAsync(); });
        Assert.AreEqual(contents, await File.ReadAllTextAsync(FilePath));
    }

    [TestMethod]
    public async Task Invalid_paths_ids_duplicates_and_timestamps_are_rejected()
    {
        await using var session = await new JsonWallpaperStore(FilePath).OpenAsync();
        var assignment = Assignment();
        foreach (var bad in new[] { assignment with { DisplayId = default }, assignment with { Path = "relative.jpg" },
            assignment with { FirstAssigned = default }, assignment with { LastConfirmed = assignment.FirstAssigned.AddDays(-1) } })
            await Assert.ThrowsExceptionAsync<WallpaperException>(() => session.SaveAsync([bad]));
        await Assert.ThrowsExceptionAsync<WallpaperException>(() => session.SaveAsync([assignment, assignment]));
        Assert.IsFalse(File.Exists(FilePath));
    }

    [TestMethod]
    public async Task Cancelled_save_preserves_original_and_cleans_temporary_file()
    {
        await using var session = await new JsonWallpaperStore(FilePath).OpenAsync();
        await session.SaveAsync([Assignment()]); var before = await File.ReadAllTextAsync(FilePath);
        using var token = new CancellationTokenSource(); token.Cancel();
        try { await session.SaveAsync([], token.Token); Assert.Fail("Expected cancellation"); } catch (OperationCanceledException) { }
        Assert.AreEqual(before, await File.ReadAllTextAsync(FilePath)); Assert.AreEqual(0, Directory.GetFiles(_directory, "*.tmp").Length);
    }

    [TestMethod]
    public async Task Oversized_registry_is_not_replaced()
    {
        await File.WriteAllTextAsync(FilePath, new string(' ', 4 * 1024 * 1024 + 1));
        await Assert.ThrowsExceptionAsync<WallpaperException>(async () => { await using var session = await new JsonWallpaperStore(FilePath).OpenAsync(); });
        Assert.AreEqual(4 * 1024 * 1024 + 1L, new FileInfo(FilePath).Length);
    }

    [TestMethod]
    public async Task Concurrent_sessions_load_committed_assignments_after_lock_release()
    {
        var first = await new JsonWallpaperStore(FilePath).OpenAsync();
        try
        {
            var waiting = new JsonWallpaperStore(FilePath).OpenAsync(); Assert.IsFalse(waiting.IsCompleted);
            var assignment = Assignment(); await first.SaveAsync([assignment]); await first.DisposeAsync();
            await using var second = await waiting; Assert.AreEqual(assignment, second.Assignments.Single());
        }
        finally { await first.DisposeAsync(); }
    }

    private static DisplayEntry Endpoint(string path, string instance = "instance-a") => new(new(7, "Identical name", path, true, false,
        new(1080, 1920), new(60, 1), new(0, 0), DisplayOrientation.Portrait, DisplayConnection.Hdmi, null, null), [])
        { IdentityEvidence = new() { DeviceInstanceId = instance } };
    private static WallpaperMonitor Monitor(string id, string? instance = null, bool attached = true) => new(id, instance, attached, WallpaperReadState.Image, @"C:\image.jpg", null);

    [TestMethod]
    public void Exact_interface_path_maps_without_any_order_or_geometry_assumption()
    {
        var endpoint = Endpoint("INTERFACE-A"); var monitor = Monitor("interface-a");
        Assert.AreEqual(monitor, WallpaperMonitorMapper.Map(endpoint, [endpoint], [Monitor("unrelated"), monitor]).Monitor);
    }

    [TestMethod]
    public void Different_wallpaper_identifier_can_map_through_setupapi_instance()
    {
        var endpoint = Endpoint("ccd-path"); var monitor = Monitor("wallpaper-path", "INSTANCE-A");
        Assert.AreEqual(monitor, WallpaperMonitorMapper.Map(endpoint, [endpoint], [monitor]).Monitor);
    }

    [TestMethod]
    public void Duplicate_mapping_detached_monitor_and_multiple_endpoints_are_unresolved()
    {
        var endpoint = Endpoint("path"); var monitor = Monitor("path");
        Assert.IsNull(WallpaperMonitorMapper.Map(endpoint, [endpoint], [monitor, monitor]).Monitor);
        Assert.IsNull(WallpaperMonitorMapper.Map(endpoint, [endpoint], [monitor with { Attached = false }]).Monitor);
        Assert.IsNull(WallpaperMonitorMapper.Map(endpoint, [endpoint, endpoint], [monitor]).Monitor);
        Assert.IsNull(WallpaperMonitorMapper.Map(endpoint, [endpoint], [Monitor("wrong")]).Monitor);
    }

    [TestMethod]
    public void Empty_native_monitor_id_is_transient_and_never_a_valid_mapping()
    {
        var endpoint = Endpoint("ccd-path");

        var mapping = WallpaperMonitorMapper.Map(endpoint, [endpoint],
            [Monitor("", "INSTANCE-A")], nativeEnumerationWasTransient: true);

        Assert.IsNull(mapping.Monitor);
        Assert.IsTrue(mapping.IsTransient);
        StringAssert.Contains(mapping.Evidence, "Transient");
    }

    [TestMethod]
    public void Fresh_enumeration_recovers_and_does_not_reuse_pre_resume_monitor_id()
    {
        var endpoint = Endpoint("ccd-path");
        var beforeResume = WallpaperMonitorMapper.Map(endpoint, [endpoint],
            [Monitor("wallpaper-path-before-resume", "INSTANCE-A")]);
        var transient = WallpaperMonitorMapper.Map(endpoint, [endpoint], [], nativeEnumerationWasTransient: true);
        var afterReconnect = WallpaperMonitorMapper.Map(endpoint, [endpoint],
            [Monitor("wallpaper-path-after-reconnect", "INSTANCE-A")]);

        Assert.AreEqual("wallpaper-path-before-resume", beforeResume.Monitor!.Id);
        Assert.IsNull(transient.Monitor);
        Assert.AreEqual("wallpaper-path-after-reconnect", afterReconnect.Monitor!.Id);
    }

    [TestMethod]
    public async Task Sta_executor_initializes_apartment_propagates_errors_and_cancellation()
    {
        Assert.AreEqual(ApartmentState.STA, await WallpaperSta.RunAsync(() => Thread.CurrentThread.GetApartmentState()));
        await Assert.ThrowsExceptionAsync<WallpaperException>(() => WallpaperSta.RunAsync<bool>(() => throw new WallpaperException("test")));
        using var token = new CancellationTokenSource(); token.Cancel();
        try { await WallpaperSta.RunAsync(() => true, token.Token); Assert.Fail("Expected cancellation"); } catch (OperationCanceledException) { }
    }

    [TestMethod]
    public async Task Wallpaper_folder_search_honors_cancellation_before_enumeration()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var enumerationStarted = false;
        var catalog = new WindowsWallpaperImageCatalog((_, _) =>
        {
            enumerationStarted = true;
            return [];
        });

        try
        {
            await catalog.FindInFolderAsync(_directory, cancellation.Token);
            Assert.Fail("Expected cancellation.");
        }
        catch (OperationCanceledException) { }

        Assert.IsFalse(enumerationStarted);
    }

    [TestMethod]
    public async Task Wallpaper_folder_search_honors_cancellation_during_enumeration()
    {
        using var cancellation = new CancellationTokenSource();
        var entriesVisited = 0;
        IEnumerable<string> Enumerate(string _, EnumerationOptions __)
        {
            entriesVisited++;
            yield return Path.Combine(_directory, "first.jpg");
            cancellation.Cancel();
            entriesVisited++;
            yield return Path.Combine(_directory, "second.jpg");
            entriesVisited++;
            yield return Path.Combine(_directory, "third.jpg");
        }
        var catalog = new WindowsWallpaperImageCatalog(Enumerate);

        try
        {
            await catalog.FindInFolderAsync(_directory, cancellation.Token);
            Assert.Fail("Expected cancellation.");
        }
        catch (OperationCanceledException) { }

        Assert.AreEqual(2, entriesVisited);
    }

    [TestMethod]
    public async Task Wallpaper_folder_search_preserves_filtering_and_case_insensitive_ordering()
    {
        var nested = Directory.CreateDirectory(Path.Combine(_directory, "nested")).FullName;
        var expected = new[]
        {
            Path.Combine(_directory, "alpha.PNG"),
            Path.Combine(nested, "Bravo.jpeg"),
            Path.Combine(_directory, "zulu.jpg")
        };
        foreach (var path in expected) await File.WriteAllTextAsync(path, "test");
        await File.WriteAllTextAsync(Path.Combine(_directory, "ignored.txt"), "test");

        var actual = await new WindowsWallpaperImageCatalog().FindInFolderAsync(_directory);

        CollectionAssert.AreEqual(expected, actual.ToArray());
    }

    [TestMethod]
    public async Task Wallpaper_folder_search_retains_inaccessible_and_reparse_point_handling()
    {
        EnumerationOptions? captured = null;
        var catalog = new WindowsWallpaperImageCatalog((_, options) =>
        {
            captured = options;
            return [];
        });

        var result = await catalog.FindInFolderAsync(_directory);

        Assert.AreEqual(0, result.Count);
        Assert.IsNotNull(captured);
        Assert.IsTrue(captured.RecurseSubdirectories);
        Assert.IsTrue(captured.IgnoreInaccessible);
        Assert.AreEqual(FileAttributes.ReparsePoint, captured.AttributesToSkip);
    }
}
