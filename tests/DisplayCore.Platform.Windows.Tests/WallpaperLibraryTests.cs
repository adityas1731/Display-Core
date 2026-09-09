using DisplayCore.Application.Displays;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Wallpapers;
using DisplayCore.Platform.Windows.Persistence;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class WallpaperLibraryTests
{
    private static readonly DisplayIdentity DisplayId = DisplayIdentity.Create();

    [TestMethod]
    public async Task Json_store_round_trips_library_metadata_and_retains_missing_source_paths()
    {
        var directory = TemporaryDirectory();
        try
        {
            var path = Path.Combine(directory, "library.json");
            var expected = new WallpaperLibraryItem(Guid.NewGuid(), @"C:\Wallpapers\missing.jpg", "missing.jpg",
                3840, 2160, DateTimeOffset.Parse("2026-09-07T12:00:00Z"));
            var store = new JsonWallpaperLibraryStore(path);

            await store.SaveAsync([expected]);
            var actual = await store.LoadAsync();

            Assert.AreEqual(1, actual.Count);
            Assert.AreEqual(expected, actual[0]);
            Assert.AreEqual(WallpaperOrientation.Landscape, actual[0].Orientation);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public async Task Json_store_rejects_unknown_schema_without_replacing_original_file()
    {
        var directory = TemporaryDirectory();
        try
        {
            var path = Path.Combine(directory, "library.json");
            await File.WriteAllTextAsync(path, "{\"SchemaVersion\":99,\"Items\":[]}");
            var original = await File.ReadAllTextAsync(path);

            await Assert.ThrowsExceptionAsync<WallpaperLibraryException>(
                () => new JsonWallpaperLibraryStore(path).LoadAsync());

            Assert.AreEqual(original, await File.ReadAllTextAsync(path));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public async Task File_and_folder_import_are_deduplicated_and_unsupported_files_are_reported()
    {
        var files = new FakeCatalog();
        files.Add(@"C:\Images\wide.jpg", 1920, 1080);
        files.Add(@"C:\Images\tall.png", 1080, 1920);
        files.Folders[@"C:\Images"] = [@"C:\Images\wide.jpg", @"C:\Images\tall.png"];
        var store = new FakeLibraryStore();
        var service = new WallpaperLibraryService(store, files);

        var initial = await service.ImportFilesAsync([@"C:\Images\wide.jpg", @"C:\Images\notes.txt"]);
        var folder = await service.ImportFolderAsync(@"C:\Images");

        Assert.AreEqual(1, initial.Added);
        Assert.AreEqual(1, initial.Unsupported);
        Assert.AreEqual(1, folder.Added);
        Assert.AreEqual(1, folder.AlreadyImported);
        Assert.AreEqual(2, service.Items.Count);
        Assert.AreEqual(2, store.Saves);
    }

    [TestMethod]
    public async Task Missing_library_files_remain_visible_as_unavailable()
    {
        var missing = new WallpaperLibraryItem(Guid.NewGuid(), @"C:\Images\gone.jpg", "gone.jpg", 1200, 800,
            DateTimeOffset.Parse("2026-09-07T12:00:00Z"));
        var store = new FakeLibraryStore { Items = [missing] };
        var files = new FakeCatalog();
        var service = new WallpaperLibraryService(store, files);

        await service.LoadAsync();

        Assert.AreEqual(1, service.Items.Count);
        Assert.IsFalse(service.Items[0].IsAvailable);
        Assert.AreEqual(missing, service.Items[0].Item);
    }

    [TestMethod]
    public async Task Search_and_orientation_filter_are_case_insensitive_and_deterministic()
    {
        var files = new FakeCatalog();
        files.Add(@"C:\Images\Zulu Portrait.png", 900, 1600);
        files.Add(@"C:\Images\alpha-landscape.jpg", 1920, 1080);
        files.Add(@"C:\Images\Alpha Square.bmp", 1000, 1000);
        var service = new WallpaperLibraryService(new FakeLibraryStore(), files);
        await service.ImportFilesAsync(files.Metadata.Keys.Reverse());

        var alpha = service.Search("ALPHA");
        var portrait = service.Search(orientation: WallpaperOrientationFilter.Portrait);

        CollectionAssert.AreEqual(new[] { "Alpha Square.bmp", "alpha-landscape.jpg" },
            alpha.Select(item => item.Item.FileName).ToArray());
        CollectionAssert.AreEqual(new[] { "Zulu Portrait.png" },
            portrait.Select(item => item.Item.FileName).ToArray());
    }

    [TestMethod]
    public async Task Apply_targets_persistent_identity_and_saves_only_after_native_readback_confirmation()
    {
        var image = Image(@"C:\Images\selected.jpg");
        var files = new FakeCatalog();
        files.Add(image.Path, image.Width, image.Height);
        var events = new List<string>();
        var provider = new FakeWallpaperProvider(events) { ConfirmRequestedPath = true };
        var assignments = new FakeAssignmentStore(events);
        var convergence = new FakeConvergence();
        var service = new WallpaperApplyService(provider, assignments, files, convergence);

        var result = await service.ApplyAsync(DisplayId, image, Snapshot(Entry(DisplayId, enumeration: 42)));

        Assert.IsTrue(result.Succeeded, result.Message);
        CollectionAssert.AreEqual(new[] { "apply:42", "inspect", "save" }, events);
        Assert.AreEqual(image.Path, assignments.Items.Single().Path);
        Assert.AreEqual(DisplayId, assignments.Items.Single().DisplayId);
        Assert.AreEqual(1, convergence.Begins);
    }

    [TestMethod]
    public async Task Readback_mismatch_does_not_persist_assignment_or_start_convergence()
    {
        var image = Image(@"C:\Images\selected.jpg");
        var files = new FakeCatalog();
        files.Add(image.Path, image.Width, image.Height);
        var events = new List<string>();
        var provider = new FakeWallpaperProvider(events) { ReadbackPath = @"C:\Images\different.jpg" };
        var assignments = new FakeAssignmentStore(events);
        var convergence = new FakeConvergence();
        var service = new WallpaperApplyService(provider, assignments, files, convergence);

        var result = await service.ApplyAsync(DisplayId, image, Snapshot(Entry(DisplayId)));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(1, provider.Writes);
        Assert.AreEqual(0, assignments.Saves);
        Assert.AreEqual(0, convergence.Begins);
        CollectionAssert.AreEqual(new[] { "apply:1", "inspect" }, events);
    }

    [TestMethod]
    public async Task Missing_file_fails_before_native_mutation()
    {
        var image = Image(@"C:\Images\missing.jpg");
        var files = new FakeCatalog();
        var provider = new FakeWallpaperProvider([]);
        var assignments = new FakeAssignmentStore([]);
        var service = new WallpaperApplyService(provider, assignments, files);

        var result = await service.ApplyAsync(DisplayId, image, Snapshot(Entry(DisplayId)));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(0, provider.Writes);
        Assert.AreEqual(0, assignments.Saves);
    }

    [TestMethod]
    public async Task Disconnected_target_identity_fails_without_falling_back_to_another_display()
    {
        var image = Image(@"C:\Images\selected.jpg");
        var files = new FakeCatalog();
        files.Add(image.Path, image.Width, image.Height);
        var provider = new FakeWallpaperProvider([]);
        var assignments = new FakeAssignmentStore([]);
        var service = new WallpaperApplyService(provider, assignments, files);

        var result = await service.ApplyAsync(DisplayId, image,
            Snapshot(Entry(DisplayIdentity.Create(), enumeration: 7)));

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(0, provider.Writes);
        Assert.AreEqual(0, assignments.Saves);
    }

    private static WallpaperLibraryItem Image(string path) => new(Guid.NewGuid(), path, Path.GetFileName(path),
        1920, 1080, DateTimeOffset.Parse("2026-09-07T12:00:00Z"));

    private static DisplaySnapshot Snapshot(params DisplayEntry[] entries) =>
        new(DateTimeOffset.Parse("2026-09-07T12:00:00Z"), entries, []);

    private static DisplayEntry Entry(DisplayIdentity id, int enumeration = 1) => new(new(enumeration, "Display",
        "monitor-" + id, true, false, new(1920, 1080), new(60, 1), new(0, 0), DisplayOrientation.Landscape,
        DisplayConnection.DisplayPort, "ABC", "1234"), [])
    {
        Identity = new(id, IdentityResult.Matched, IdentityConfidence.Exact, "Fixture", []),
        IdentityEvidence = new() { Manufacturer = "ABC", Product = "1234", SerialNumber = id.ToString() },
        ConnectionEvidence = new(DisplayConnection.DisplayPort, "monitor-" + id, "adapter", "luid", "DISPLAY1", 0, 1, 0)
    };

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "DisplayCore.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class FakeCatalog : IWallpaperImageCatalog
    {
        public Dictionary<string, WallpaperImageMetadata> Metadata { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string[]> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
        public void Add(string path, uint width, uint height) =>
            Metadata[path] = new(path, Path.GetFileName(path), width, height);
        public bool FileExists(string path) => Metadata.ContainsKey(path);
        public bool IsSupported(string path) => new[] { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff" }
            .Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        public Task<WallpaperImageMetadata> InspectAsync(string path, CancellationToken cancellationToken = default) =>
            Metadata.TryGetValue(path, out var item) ? Task.FromResult(item)
                : throw new WallpaperLibraryException("Missing fixture image.");
        public Task<IReadOnlyList<string>> FindInFolderAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(Folders.GetValueOrDefault(path) ?? []);
    }

    private sealed class FakeLibraryStore : IWallpaperLibraryStore
    {
        public WallpaperLibraryItem[] Items = [];
        public int Saves;
        public Task<IReadOnlyList<WallpaperLibraryItem>> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WallpaperLibraryItem>>(Items);
        public Task SaveAsync(IReadOnlyList<WallpaperLibraryItem> items, CancellationToken cancellationToken = default)
        { Items = items.ToArray(); Saves++; return Task.CompletedTask; }
    }

    private sealed class FakeWallpaperProvider(List<string> events) : IWallpaperProvider
    {
        public bool ConfirmRequestedPath;
        public string? ReadbackPath;
        public string? RequestedPath;
        public int EnumerationId;
        public int Writes;
        public bool FileExists(string path) => true;
        public Task ApplyAsync(DisplayEntry display, string path, CancellationToken cancellationToken = default)
        {
            Writes++; EnumerationId = display.Display.EnumerationId; RequestedPath = path;
            events.Add("apply:" + EnumerationId); return Task.CompletedTask;
        }
        public Task<WallpaperInspection> InspectAsync(IReadOnlyList<DisplayEntry> displays,
            CancellationToken cancellationToken = default)
        {
            events.Add("inspect");
            var path = ConfirmRequestedPath ? RequestedPath : ReadbackPath;
            return Task.FromResult(new WallpaperInspection(
                [new(EnumerationId, WallpaperReadState.Image, path, "Fixture mapping")], "Fill", true));
        }
    }

    private sealed class FakeAssignmentStore(List<string> events) : IWallpaperStore, IWallpaperStoreSession
    {
        public WallpaperAssignment[] Items = [];
        public int Saves;
        public IReadOnlyList<WallpaperAssignment> Assignments => Items;
        public Task<IWallpaperStoreSession> OpenAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IWallpaperStoreSession>(this);
        public Task SaveAsync(IReadOnlyList<WallpaperAssignment> assignments,
            CancellationToken cancellationToken = default)
        { events.Add("save"); Items = assignments.ToArray(); Saves++; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeConvergence : IDisplayConvergenceSource
    {
        public int Begins;
        public void BeginConvergence() => Begins++;
        public void Reconciled(DisplaySnapshot snapshot) { }
    }
}
