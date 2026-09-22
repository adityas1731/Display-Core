using DisplayCore.Application.Displays;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Wallpapers;
using DisplayCore.Platform.Windows.Persistence;
using DisplayCore.Platform.Windows;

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
    public void Library_selection_supports_single_multiple_deselect_and_cancel_without_apply_state()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var selection = new WallpaperLibrarySelection();

        selection.Begin();
        Assert.IsTrue(selection.Toggle(first));
        Assert.IsTrue(selection.HasSelection);
        Assert.IsTrue(selection.Toggle(second));
        CollectionAssert.AreEquivalent(new[] { first, second }, selection.Selected.ToArray());
        Assert.IsTrue(selection.Toggle(first));
        CollectionAssert.AreEqual(new[] { second }, selection.Selected.ToArray());
        Assert.IsTrue(selection.IsActive);
        Assert.IsTrue(selection.Toggle(second));
        Assert.IsFalse(selection.IsActive);
        Assert.IsFalse(selection.HasSelection);
        Assert.AreEqual(0, selection.Selected.Count);

        selection.Begin();
        Assert.IsTrue(selection.Toggle(first));
        selection.Cancel();
        Assert.IsFalse(selection.IsActive);
        Assert.AreEqual(0, selection.Selected.Count);
    }

    [TestMethod]
    public void Apply_and_removal_selection_are_independent_and_page_entry_clears_only_removal()
    {
        var apply = Guid.NewGuid();
        var removal = Guid.NewGuid();
        var state = new WallpaperInteractionState();

        state.SelectForApply(apply);
        Assert.AreEqual(apply, state.ApplySelection);
        Assert.AreEqual(0, state.Removal.Selected.Count);

        state.Removal.Begin();
        state.Removal.Toggle(removal);
        Assert.AreEqual(apply, state.ApplySelection);
        CollectionAssert.AreEqual(new[] { removal }, state.Removal.Selected.ToArray());

        state.SelectForApply(Guid.NewGuid());
        Assert.AreEqual(removal, state.Removal.Selected.Single());
        state.Removal.Cancel();
        Assert.IsNotNull(state.ApplySelection);
        Assert.AreEqual(0, state.Removal.Selected.Count);

        state.Removal.Begin();
        state.Removal.Toggle(removal);
        state.EnterPage();
        Assert.AreEqual(0, state.Removal.Selected.Count);
        Assert.IsNotNull(state.ApplySelection);
    }

    [TestMethod]
    public void Wallpaper_tile_selects_only_for_apply_and_does_not_change_removal_selection()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var removal = Guid.NewGuid();
        var state = new WallpaperInteractionState();
        state.Removal.Select([removal]);

        state.SelectForApply(first);
        Assert.AreEqual(first, state.ApplySelection);
        CollectionAssert.AreEqual(new[] { removal }, state.Removal.Selected.ToArray());
        Assert.IsTrue(state.Removal.IsActive);

        state.SelectForApply(second);
        Assert.AreEqual(second, state.ApplySelection);
        CollectionAssert.AreEqual(new[] { removal }, state.Removal.Selected.ToArray());

        state.SelectForApply(first);
        Assert.AreEqual(first, state.ApplySelection);
        CollectionAssert.AreEqual(new[] { removal }, state.Removal.Selected.ToArray());
    }

    [TestMethod]
    public void Selecting_a_different_wallpaper_clears_transient_display_targets()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var laptop = DisplayIdentity.Create();
        var state = new WallpaperInteractionState();
        state.SelectForApply(first);
        state.SetApplyTarget(laptop, true);

        state.SelectForApply(second);

        Assert.AreEqual(second, state.ApplySelection);
        Assert.AreEqual(0, state.ApplyTargets.Count);
    }

    [TestMethod]
    public void Successful_apply_clears_succeeded_targets_while_failures_remain_for_retry()
    {
        var laptop = DisplayIdentity.Create();
        var external = DisplayIdentity.Create();
        var state = new WallpaperInteractionState();
        state.SelectForApply(Guid.NewGuid());
        state.SetApplyTarget(laptop, true);
        state.SetApplyTarget(external, true);

        state.CompleteApply([
            new(laptop, true, "Applied"),
            new(external, false, "Retry")]);

        CollectionAssert.AreEqual(new[] { external }, state.ApplyTargets.ToArray());
    }

    [TestMethod]
    public void Clearing_or_closing_apply_operation_clears_wallpaper_and_targets()
    {
        var state = new WallpaperInteractionState();
        state.SelectForApply(Guid.NewGuid());
        state.SetApplyTarget(DisplayIdentity.Create(), true);

        state.ClearApply();

        Assert.IsNull(state.ApplySelection);
        Assert.AreEqual(0, state.ApplyTargets.Count);
    }

    [TestMethod]
    public void Intentional_multi_display_selection_is_retained_until_apply_completes()
    {
        var first = DisplayIdentity.Create();
        var second = DisplayIdentity.Create();
        var state = new WallpaperInteractionState();
        state.SelectForApply(Guid.NewGuid());
        state.SetApplyTarget(first, true);
        state.SetApplyTarget(second, true);

        CollectionAssert.AreEquivalent(new[] { first, second }, state.ApplyTargets.ToArray());

        state.CompleteApply([new(first, true, "Applied"), new(second, true, "Applied")]);
        Assert.AreEqual(0, state.ApplyTargets.Count);
    }

    [TestMethod]
    public void Bulk_removal_selection_can_select_and_clear_the_visible_subset()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var hidden = Guid.NewGuid();
        var state = new WallpaperInteractionState();
        var apply = Guid.NewGuid();
        state.SelectForApply(apply);

        state.Removal.Select([first, second, hidden]);
        CollectionAssert.AreEquivalent(new[] { first, second, hidden },
            state.Removal.Selected.ToArray());

        state.Removal.Deselect([first, second]);
        CollectionAssert.AreEqual(new[] { hidden }, state.Removal.Selected.ToArray());
        Assert.IsTrue(state.Removal.IsActive);
        Assert.AreEqual(apply, state.ApplySelection);

        state.Removal.Deselect([hidden]);
        Assert.IsFalse(state.Removal.IsActive);
        Assert.AreEqual(0, state.Removal.Selected.Count);
        Assert.AreEqual(apply, state.ApplySelection);
    }

    [TestMethod]
    public async Task Removing_library_items_persists_without_deleting_source_and_reimport_works()
    {
        var directory = TemporaryDirectory();
        try
        {
            var path = Path.Combine(directory, "wallpaper.jpg");
            await File.WriteAllTextAsync(path, "fixture");
            var files = new FakeCatalog();
            files.Add(path, 1920, 1080);
            var store = new FakeLibraryStore();
            var service = new WallpaperLibraryService(store, files);
            await service.ImportFilesAsync([path]);
            var original = service.Items.Single().Item;

            Assert.AreEqual(1, await service.RemoveAsync([original.Id]));
            Assert.IsTrue(File.Exists(path));
            Assert.AreEqual(0, service.Items.Count);
            Assert.AreEqual(0, store.Items.Length);

            var reloaded = new WallpaperLibraryService(store, files);
            await reloaded.LoadAsync();
            Assert.AreEqual(0, reloaded.Items.Count);
            Assert.AreEqual(1, (await reloaded.ImportFilesAsync([path])).Added);
            Assert.AreEqual(1, reloaded.Items.Count);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public async Task Removing_multiple_available_and_unavailable_items_is_safe_and_does_not_call_wallpaper_platform()
    {
        var available = Image(@"C:\Images\available.jpg");
        var unavailable = Image(@"C:\Images\missing.jpg");
        var retained = Image(@"C:\Images\retained.jpg");
        var store = new FakeLibraryStore { Items = [available, unavailable, retained] };
        var files = new FakeCatalog();
        files.Add(available.Path, available.Width, available.Height);
        files.Add(retained.Path, retained.Width, retained.Height);
        var service = new WallpaperLibraryService(store, files);
        await service.LoadAsync();

        var removed = await service.RemoveAsync([available.Id, unavailable.Id]);

        Assert.AreEqual(2, removed);
        CollectionAssert.AreEqual(new[] { retained.Id }, service.Items.Select(item => item.Item.Id).ToArray());
        CollectionAssert.AreEqual(new[] { retained.Id }, store.Items.Select(item => item.Id).ToArray());
    }

    [TestMethod]
    public async Task Failed_remove_save_preserves_in_memory_library()
    {
        var image = Image(@"C:\Images\keep.jpg");
        var store = new FakeLibraryStore { Items = [image], FailSave = true };
        var service = new WallpaperLibraryService(store, new FakeCatalog());
        await service.LoadAsync();

        await Assert.ThrowsExceptionAsync<WallpaperLibraryException>(() => service.RemoveAsync([image.Id]));

        Assert.AreEqual(image, service.Items.Single().Item);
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
        var snapshot = Snapshot(Entry(DisplayId, enumeration: 42));
        var displays = new FakeDisplays(snapshot);
        var service = new WallpaperApplyService(displays, provider, assignments, files, convergence);

        var result = await service.ApplyAsync(DisplayId, image, snapshot);

        Assert.IsTrue(result.Succeeded, result.Message);
        CollectionAssert.AreEqual(new[] { "apply:42", "inspect", "save" }, events);
        Assert.AreEqual(image.Path, assignments.Items.Single().Path);
        Assert.AreEqual(DisplayId, assignments.Items.Single().DisplayId);
        Assert.AreEqual(1, convergence.Begins);
        Assert.AreEqual(1, provider.ExplicitWrites);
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
        var snapshot = Snapshot(Entry(DisplayId));
        var service = new WallpaperApplyService(new FakeDisplays(snapshot), provider, assignments, files, convergence);

        var result = await service.ApplyAsync(DisplayId, image, snapshot);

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
        var snapshot = Snapshot(Entry(DisplayId));
        var service = new WallpaperApplyService(new FakeDisplays(snapshot), provider, assignments, files);

        var result = await service.ApplyAsync(DisplayId, image, snapshot);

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
        var current = Snapshot(Entry(DisplayIdentity.Create(), enumeration: 7));
        var service = new WallpaperApplyService(new FakeDisplays(current), provider, assignments, files);

        var result = await service.ApplyAsync(DisplayId, image, current);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(0, provider.Writes);
        Assert.AreEqual(0, assignments.Saves);
    }

    [TestMethod]
    public async Task Manual_apply_uses_fresh_identity_resolution_and_fresh_post_apply_readback()
    {
        var image = Image(@"C:\Images\selected.jpg");
        var files = new FakeCatalog();
        files.Add(image.Path, image.Width, image.Height);
        var stale = Snapshot(Entry(DisplayId, enumeration: 1));
        var beforeApply = Snapshot(Entry(DisplayId, enumeration: 42));
        var readback = Snapshot(Entry(DisplayId, enumeration: 84));
        var displays = new FakeDisplays(beforeApply, readback);
        var provider = new FakeWallpaperProvider([]) { ConfirmRequestedPath = true };
        var assignments = new FakeAssignmentStore([]);
        var service = new WallpaperApplyService(displays, provider, assignments, files);

        var result = await service.ApplyAsync(DisplayId, image, stale);

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.AreEqual(2, displays.Reads);
        Assert.AreEqual(42, provider.EnumerationId, "The stale pre-resume endpoint must not be used for mutation.");
        Assert.AreEqual(DisplayId, assignments.Items.Single().DisplayId);
    }

    [TestMethod]
    public async Task Transient_manual_mapping_failure_never_persists_success()
    {
        var image = Image(@"C:\Images\selected.jpg");
        var files = new FakeCatalog();
        files.Add(image.Path, image.Width, image.Height);
        var snapshot = Snapshot(Entry(DisplayId));
        var provider = new FakeWallpaperProvider([]) { TransientApplyFailure = true };
        var assignments = new FakeAssignmentStore([]);
        var service = new WallpaperApplyService(new FakeDisplays(snapshot), provider, assignments, files);

        var result = await service.ApplyAsync(DisplayId, image, snapshot);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(0, assignments.Saves);
        StringAssert.Contains(result.Message, "temporarily unavailable");
    }

    [TestMethod]
    public async Task Spotlight_apply_failure_explains_how_to_enable_picture_mode()
    {
        var image = Image(@"C:\Images\selected.jpg");
        var files = new FakeCatalog();
        files.Add(image.Path, image.Width, image.Height);
        var snapshot = Snapshot(Entry(DisplayId));
        var provider = new FakeWallpaperProvider([])
        {
            ApplyFailure = new WallpaperModeException(WallpaperDesktopState.Spotlight,
                "Windows Spotlight is managing the background.")
        };
        var assignments = new FakeAssignmentStore([]);
        var service = new WallpaperApplyService(new FakeDisplays(snapshot), provider, assignments, files);

        var result = await service.ApplyAsync(DisplayId, image, snapshot);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "Windows Spotlight");
        StringAssert.Contains(result.Message, "Background settings");
        StringAssert.Contains(result.Message, "Picture");
        Assert.AreEqual(0, assignments.Saves);
    }

    [TestMethod]
    public async Task Slideshow_apply_failure_explains_how_to_enable_picture_mode()
    {
        var image = Image(@"C:\Images\selected.jpg");
        var files = new FakeCatalog();
        files.Add(image.Path, image.Width, image.Height);
        var snapshot = Snapshot(Entry(DisplayId));
        var provider = new FakeWallpaperProvider([])
        {
            ApplyFailure = new WallpaperModeException(WallpaperDesktopState.Slideshow,
                "Slideshow is managing the background.")
        };
        var service = new WallpaperApplyService(new FakeDisplays(snapshot), provider,
            new FakeAssignmentStore([]), files);

        var result = await service.ApplyAsync(DisplayId, image, snapshot);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "Slideshow");
        StringAssert.Contains(result.Message, "Background settings");
        StringAssert.Contains(result.Message, "Picture");
    }

    [TestMethod]
    public async Task Multi_display_apply_verifies_every_target_and_reports_partial_failure()
    {
        var secondId = DisplayIdentity.Create();
        var image = Image(@"C:\Images\selected.jpg");
        var files = new FakeCatalog();
        files.Add(image.Path, image.Width, image.Height);
        var snapshot = Snapshot(Entry(DisplayId, enumeration: 1), Entry(secondId, enumeration: 2));
        var provider = new FakeWallpaperProvider([]) { ConfirmRequestedPath = true };
        provider.FailEnumerationIds.Add(2);
        var assignments = new FakeAssignmentStore([]);
        var service = new WallpaperApplyService(new FakeDisplays(snapshot), provider, assignments, files);

        var result = await service.ApplyManyAsync([DisplayId, secondId], image, snapshot);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(1, result.SucceededCount);
        Assert.AreEqual(1, result.FailedCount);
        Assert.IsTrue(result.Results.Single(item => item.DisplayId == DisplayId).Succeeded);
        Assert.IsFalse(result.Results.Single(item => item.DisplayId == secondId).Succeeded);
        Assert.AreEqual(2, provider.Writes);
        Assert.AreEqual(DisplayId, assignments.Items.Single().DisplayId);
    }

    [TestMethod]
    public async Task Explicit_restore_reapplies_each_distinct_saved_wallpaper_and_marks_it_restored()
    {
        var secondId = DisplayIdentity.Create();
        var thirdId = DisplayIdentity.Create();
        var snapshot = Snapshot(Entry(DisplayId, 1), Entry(secondId, 2), Entry(thirdId, 3));
        var now = DateTimeOffset.Parse("2026-09-20T10:00:00Z");
        var saved = new[]
        {
            new WallpaperAssignment(DisplayId, @"C:\Images\first.jpg", now, now, null),
            new WallpaperAssignment(secondId, @"C:\Images\second.jpg", now, now, null),
            new WallpaperAssignment(thirdId, @"C:\Images\third.jpg", now, now, null)
        };
        var files = new FakeCatalog();
        foreach (var assignment in saved) files.Add(assignment.Path!, 1920, 1080);
        var provider = new FakeWallpaperProvider([]) { ConfirmRequestedPath = true };
        var assignments = new FakeAssignmentStore([]) { Items = saved };
        var convergence = new FakeConvergence();
        var service = new WallpaperApplyService(new FakeDisplays(snapshot), provider, assignments,
            files, convergence);

        var result = await service.RestoreSavedAsync();

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(3, result.SucceededCount);
        Assert.AreEqual(3, provider.Applications.Count);
        foreach (var assignment in saved)
            Assert.IsTrue(provider.Applications.Any(application => application.Path == assignment.Path));
        Assert.IsTrue(assignments.Items.All(item => item.LastRestored is not null));
        CollectionAssert.AreEquivalent(saved.Select(item => item.Path).ToArray(),
            assignments.Items.Select(item => item.Path).ToArray());
        Assert.AreEqual(1, convergence.Begins);
    }

    [TestMethod]
    public async Task Explicit_restore_preserves_disconnected_assignment_without_writing_to_it()
    {
        var disconnectedId = DisplayIdentity.Create();
        var snapshot = Snapshot(Entry(DisplayId, 1));
        var now = DateTimeOffset.Parse("2026-09-20T10:00:00Z");
        var saved = new[]
        {
            new WallpaperAssignment(DisplayId, @"C:\Images\connected.jpg", now, now, null),
            new WallpaperAssignment(disconnectedId, @"C:\Images\disconnected.jpg", now, now, null)
        };
        var files = new FakeCatalog();
        foreach (var assignment in saved) files.Add(assignment.Path!, 1920, 1080);
        var provider = new FakeWallpaperProvider([]) { ConfirmRequestedPath = true };
        var assignments = new FakeAssignmentStore([]) { Items = saved };
        var service = new WallpaperApplyService(new FakeDisplays(snapshot), provider, assignments, files);

        var result = await service.RestoreSavedAsync();

        Assert.AreEqual(1, result.Results.Count);
        Assert.AreEqual(1, provider.Applications.Count);
        Assert.AreEqual(@"C:\Images\connected.jpg", provider.Applications.Single().Path);
        Assert.AreEqual(2, assignments.Items.Length);
        Assert.IsNull(assignments.Items.Single(item => item.DisplayId == disconnectedId).LastRestored);
    }

    [TestMethod]
    public async Task Explicit_restore_in_spotlight_fails_without_changing_saved_assignments()
    {
        var snapshot = Snapshot(Entry(DisplayId));
        var now = DateTimeOffset.Parse("2026-09-20T10:00:00Z");
        var saved = new WallpaperAssignment(DisplayId, @"C:\Images\saved.jpg", now, now, null);
        var files = new FakeCatalog();
        files.Add(saved.Path!, 1920, 1080);
        var provider = new FakeWallpaperProvider([])
        {
            ApplyFailure = new WallpaperModeException(WallpaperDesktopState.Spotlight,
                "Windows Spotlight is managing the background.")
        };
        var assignments = new FakeAssignmentStore([]) { Items = [saved] };
        var convergence = new FakeConvergence();
        var service = new WallpaperApplyService(new FakeDisplays(snapshot), provider, assignments,
            files, convergence);

        var result = await service.RestoreSavedAsync();

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Results.Single().Message, "Windows Spotlight");
        Assert.AreEqual(0, assignments.Saves);
        Assert.AreEqual(saved, assignments.Items.Single());
        Assert.AreEqual(0, convergence.Begins);
    }

    [TestMethod]
    public void Wallpaper_settings_action_targets_background_personalization()
    {
        Assert.AreEqual("ms-settings:personalization-background", WindowsShell.WallpaperSettingsUri.OriginalString);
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
        public bool FailSave;
        public Task<IReadOnlyList<WallpaperLibraryItem>> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WallpaperLibraryItem>>(Items);
        public Task SaveAsync(IReadOnlyList<WallpaperLibraryItem> items, CancellationToken cancellationToken = default)
        {
            if (FailSave) throw new WallpaperLibraryException("Fixture save failure.");
            Items = items.ToArray(); Saves++; return Task.CompletedTask;
        }
    }

    private sealed class FakeWallpaperProvider(List<string> events) : IWallpaperProvider
    {
        public bool ConfirmRequestedPath;
        public string? ReadbackPath;
        public string? RequestedPath;
        public int EnumerationId;
        public int Writes;
        public int ExplicitWrites;
        public bool TransientApplyFailure;
        public WallpaperException? ApplyFailure;
        public List<(int EnumerationId, string Path)> Applications { get; } = [];
        public HashSet<int> FailEnumerationIds { get; } = [];
        public bool FileExists(string path) => true;
        private Task ApplyCoreAsync(DisplayEntry display, string path, CancellationToken cancellationToken)
        {
            Writes++; EnumerationId = display.Display.EnumerationId; RequestedPath = path;
            Applications.Add((EnumerationId, path));
            events.Add("apply:" + EnumerationId);
            if (ApplyFailure is not null) throw ApplyFailure;
            if (TransientApplyFailure || FailEnumerationIds.Contains(EnumerationId))
                throw new WallpaperTransientException("Wallpaper monitor mapping is temporarily unavailable.");
            return Task.CompletedTask;
        }
        public Task ApplyExplicitAsync(DisplayEntry display, string path,
            CancellationToken cancellationToken = default)
        {
            ExplicitWrites++;
            return ApplyCoreAsync(display, path, cancellationToken);
        }
        public Task<WallpaperInspection> InspectAsync(IReadOnlyList<DisplayEntry> displays,
            CancellationToken cancellationToken = default)
        {
            events.Add("inspect");
            var path = ConfirmRequestedPath ? RequestedPath : ReadbackPath;
            return Task.FromResult(new WallpaperInspection(displays.Select(display =>
                new WallpaperObservation(display.Display.EnumerationId, WallpaperReadState.Image,
                    path, "Fixture mapping")).ToArray(), "Fill", true));
        }
    }

    private sealed class FakeDisplays(params DisplaySnapshot[] snapshots) : IDisplayProvider
    {
        private readonly Queue<DisplaySnapshot> _snapshots = new(snapshots);
        private DisplaySnapshot _last = snapshots.Last();
        public int Reads;
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            if (_snapshots.Count > 0) _last = _snapshots.Dequeue();
            return Task.FromResult(_last);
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
