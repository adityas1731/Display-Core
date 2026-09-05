using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;
using DisplayCore.Platform.Windows.Persistence;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class DisplayRegistryTests
{
    private string _directory = null!;
    private string RegistryPath => Path.Combine(_directory, "displays.json");
    [TestInitialize] public void Initialize() => _directory = Directory.CreateTempSubdirectory("DisplayCore-tests-").FullName;
    [TestCleanup] public void Cleanup() => Directory.Delete(_directory, recursive: true);

    private static KnownDisplay Known() => new(DisplayIdentity.Create(), "TV", new()
    {
        Manufacturer = "ABC", Product = "1234", SerialNumber = "UNIQUE123", HardwareIds = ["MONITOR\\ABC1234"]
    }, IdentityConfidence.Strong, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null);

    [TestMethod]
    public async Task Registry_roundtrip_and_replacement_retain_ids_and_previous_generation()
    {
        var known = Known();
        await using (var session = await new JsonDisplayRegistryStore(RegistryPath).OpenAsync())
        {
            Assert.AreEqual(0, session.Displays.Count);
            await session.SaveAsync([known]);
        }
        await using (var session = await new JsonDisplayRegistryStore(RegistryPath).OpenAsync())
        {
            Assert.AreEqual(known.Id, session.Displays[0].Id);
            Assert.AreEqual("UNIQUE123", session.Displays[0].Evidence.SerialNumber);
            await session.SaveAsync([known with { FriendlyName = "Updated" }]);
        }
        await using var backup = await new JsonDisplayRegistryStore(RegistryPath + ".bak").OpenAsync();
        Assert.AreEqual("TV", backup.Displays[0].FriendlyName);
        Assert.AreEqual(0, Directory.GetFiles(_directory, "*.tmp").Length);
    }

    [DataTestMethod]
    [DataRow("broken json")]
    [DataRow("{\"SchemaVersion\":2,\"Displays\":[]}")]
    [DataRow("{\"SchemaVersion\":1,\"Displays\":null}")]
    [DataRow("{\"SchemaVersion\":1,\"Displays\":[null]}")]
    public async Task Corrupt_or_future_schema_is_preserved(string contents)
    {
        await File.WriteAllTextAsync(RegistryPath, contents);
        await Assert.ThrowsExceptionAsync<DisplayRegistryException>(async () =>
        { await using var session = await new JsonDisplayRegistryStore(RegistryPath).OpenAsync(); });
        Assert.AreEqual(contents, await File.ReadAllTextAsync(RegistryPath));
    }

    [TestMethod]
    public async Task Cancelled_write_preserves_existing_registry()
    {
        await using var session = await new JsonDisplayRegistryStore(RegistryPath).OpenAsync();
        await session.SaveAsync([Known()]);
        var before = await File.ReadAllTextAsync(RegistryPath);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        try { await session.SaveAsync([], cancelled.Token); Assert.Fail("Expected cancellation"); }
        catch (OperationCanceledException) { }
        Assert.AreEqual(before, await File.ReadAllTextAsync(RegistryPath));
        Assert.AreEqual(0, Directory.GetFiles(_directory, "*.tmp").Length);
    }

    [TestMethod]
    public async Task Concurrent_store_sessions_wait_then_load_committed_state()
    {
        var first = await new JsonDisplayRegistryStore(RegistryPath).OpenAsync();
        try
        {
            var waiting = new JsonDisplayRegistryStore(RegistryPath).OpenAsync();
            Assert.IsFalse(waiting.IsCompleted);
            var known = Known();
            await first.SaveAsync([known]);
            await first.DisposeAsync();
            await using var second = await waiting;
            Assert.AreEqual(known.Id, second.Displays[0].Id);
        }
        finally { await first.DisposeAsync(); }
    }

    [TestMethod]
    public async Task Duplicate_and_empty_ids_are_rejected_before_write()
    {
        await using var session = await new JsonDisplayRegistryStore(RegistryPath).OpenAsync();
        var known = Known();
        await Assert.ThrowsExceptionAsync<DisplayRegistryException>(() => session.SaveAsync([known, known]));
        await Assert.ThrowsExceptionAsync<DisplayRegistryException>(() => session.SaveAsync([known with { Id = default }]));
        Assert.IsFalse(File.Exists(RegistryPath));
    }

    [TestMethod]
    public async Task Discovery_restart_absence_and_reconnect_use_persisted_registry()
    {
        var native = new FixtureProvider();
        var first = await new IdentityDisplayProvider(native, new JsonDisplayRegistryStore(RegistryPath)).GetDisplaysAsync();
        var id = first.Displays[0].Identity!.Id;
        native.Empty = true;
        var absent = await new IdentityDisplayProvider(native, new JsonDisplayRegistryStore(RegistryPath)).GetDisplaysAsync();
        Assert.AreEqual(1, absent.KnownDisplays.Count);
        Assert.IsFalse(absent.KnownDisplays[0].IsAvailable);
        native.Empty = false;
        var restart = await new IdentityDisplayProvider(native, new JsonDisplayRegistryStore(RegistryPath)).GetDisplaysAsync();
        Assert.AreEqual(id, restart.Displays[0].Identity!.Id);
        Assert.IsTrue(restart.KnownDisplays[0].IsAvailable);
        Assert.AreEqual(IdentityResult.Matched, restart.Displays[0].Identity!.Result);
    }

    [TestMethod]
    public async Task Storage_failure_keeps_native_displays_and_reports_no_persistent_ids()
    {
        await File.WriteAllTextAsync(RegistryPath, "corrupt");
        var snapshot = await new IdentityDisplayProvider(new FixtureProvider(), new JsonDisplayRegistryStore(RegistryPath)).GetDisplaysAsync();
        Assert.AreEqual(1, snapshot.Displays.Count);
        Assert.IsNull(snapshot.Displays[0].Identity!.Id);
        Assert.AreEqual(IdentityResult.Unavailable, snapshot.Displays[0].Identity!.Result);
        Assert.AreEqual(1, snapshot.Warnings.Count);
        Assert.AreEqual("corrupt", await File.ReadAllTextAsync(RegistryPath));
    }

    [TestMethod]
    public async Task Failed_save_does_not_expose_new_unpersisted_id()
    {
        var snapshot = await new IdentityDisplayProvider(new FixtureProvider(), new FailingStore()).GetDisplaysAsync();
        Assert.IsNull(snapshot.Displays[0].Identity!.Id);
        Assert.AreEqual(IdentityResult.Unavailable, snapshot.Displays[0].Identity!.Result);
    }

    private sealed class FixtureProvider : IDisplayProvider
    {
        public bool Empty { get; set; }
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new DisplaySnapshot(DateTimeOffset.UtcNow, Empty ? [] : [new(new(1, "TV", "path", true, true,
                new(1920, 1080), new(60, 1), new(0, 0), DisplayOrientation.Landscape, DisplayConnection.Hdmi, null, null), [])
                { IdentityEvidence = Known().Evidence }], []));
    }
    private sealed class FailingStore : IDisplayRegistryStore, IDisplayRegistrySession
    {
        public IReadOnlyList<KnownDisplay> Displays => [];
        public Task<IDisplayRegistrySession> OpenAsync(CancellationToken cancellationToken = default) => Task.FromResult<IDisplayRegistrySession>(this);
        public Task SaveAsync(IReadOnlyList<KnownDisplay> displays, CancellationToken cancellationToken = default)
            => throw new DisplayRegistryException("Test write failure");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
