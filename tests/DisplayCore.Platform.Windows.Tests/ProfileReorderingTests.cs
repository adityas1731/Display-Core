using DisplayCore.Application.Presentation;
using DisplayCore.Platform.Windows.Persistence;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class ProfileReorderingTests
{
    private static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid C = Guid.Parse("00000000-0000-0000-0000-000000000003");
    private static readonly Guid D = Guid.Parse("00000000-0000-0000-0000-000000000004");

    [TestMethod]
    public async Task Missing_preference_preserves_existing_default_order()
    {
        using var files = new TemporaryOrder();
        var order = new ProfileOrderPreferences(new JsonProfileOrderStore(files.Path));
        await order.LoadAsync();
        CollectionAssert.AreEqual(new[] { C, A, B }, order.Order(new[] { C, A, B }, id => id).ToArray());
        Assert.IsFalse(File.Exists(files.Path));
    }

    [TestMethod]
    public async Task Moving_to_top_and_bottom_roundtrips_after_restart_without_changing_profile_files()
    {
        using var files = new TemporaryOrder();
        var profilesPath = System.IO.Path.Combine(files.Directory, "profiles.json");
        await File.WriteAllTextAsync(profilesPath, "untouched profile definitions");
        var order = new ProfileOrderPreferences(new JsonProfileOrderStore(files.Path));
        Assert.IsTrue(await order.MoveAsync([A, B, C], C, 0));
        var restarted = new ProfileOrderPreferences(new JsonProfileOrderStore(files.Path));
        await restarted.LoadAsync();
        CollectionAssert.AreEqual(new[] { C, A, B }, restarted.Order(new[] { A, B, C }, id => id).ToArray());
        Assert.IsTrue(await restarted.MoveAsync([C, A, B], C, 2));
        await order.LoadAsync();
        CollectionAssert.AreEqual(new[] { A, B, C }, order.Order(new[] { C, B, A }, id => id).ToArray());
        Assert.AreEqual("untouched profile definitions", await File.ReadAllTextAsync(profilesPath));
    }

    [TestMethod]
    public async Task Deleted_ids_are_ignored_and_new_profiles_follow_saved_order()
    {
        using var files = new TemporaryOrder();
        var order = new ProfileOrderPreferences(new JsonProfileOrderStore(files.Path));
        await order.MoveAsync([A, B, C], C, 0);
        CollectionAssert.AreEqual(new[] { C, B, D }, order.Order(new[] { D, B, C }, id => id).ToArray());
        await order.MoveAsync([C, B, D], D, 0);
        var saved = await new JsonProfileOrderStore(files.Path).LoadAsync();
        CollectionAssert.AreEqual(new[] { D, C, B }, saved.ToArray());
    }

    [TestMethod]
    public async Task Noop_invalid_and_outside_drops_do_not_write()
    {
        var store = new MemoryOrderStore();
        var order = new ProfileOrderPreferences(store);
        Assert.IsFalse(await order.MoveAsync([A, B], A, 0));
        Assert.IsFalse(await order.MoveAsync([A, B], C, 0));
        Assert.IsFalse(await order.MoveAsync([A, B], A, -1));
        Assert.IsFalse(await order.MoveAsync([A, B], A, 2));
        Assert.AreEqual(0, store.Writes);
    }

    [TestMethod]
    public async Task Failed_and_canceled_saves_do_not_change_visible_order()
    {
        var store = new MemoryOrderStore();
        var order = new ProfileOrderPreferences(store);
        await order.MoveAsync([A, B, C], C, 0);
        store.Fail = true;
        await Assert.ThrowsExceptionAsync<ProfileOrderException>(() => order.MoveAsync([C, A, B], B, 0));
        CollectionAssert.AreEqual(new[] { C, A, B }, order.Order(new[] { A, B, C }, id => id).ToArray());
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => order.MoveAsync([C, A, B], B, 0, canceled.Token));
        CollectionAssert.AreEqual(new[] { C, A, B }, order.Order(new[] { A, B, C }, id => id).ToArray());
    }

    [DataTestMethod]
    [DataRow(-50d, 0)]
    [DataRow(40d, 0)]
    [DataRow(41d, 1)]
    [DataRow(160d, 1)]
    [DataRow(161d, 2)]
    [DataRow(1000d, 3)]
    public void Pointer_midpoints_select_a_stable_insertion_position(double center, int expected) =>
        Assert.AreEqual(expected, ProfileOrderPreferences.InsertionIndex(center, [40, 160, 280]));

    [DataTestMethod]
    [DataRow(0, 2, 260d, 0d, -130d, -130d)]
    [DataRow(2, 0, 0d, 130d, 130d, 0d)]
    [DataRow(1, 2, 260d, 0d, 0d, -130d)]
    [DataRow(1, 0, 0d, 130d, 0d, 0d)]
    [DataRow(1, 1, 130d, 0d, 0d, 0d)]
    public void Live_preview_moves_neighbors_and_reserves_one_full_card_slot(
        int source, int destination, double gapTop, double a, double b, double c)
    {
        var preview = new ProfileReorderLayout([120, 120, 120], 10).Preview(source, destination);
        CollectionAssert.AreEqual(new[] { a, b, c }, preview.Offsets.ToArray());
        Assert.AreEqual(gapTop, preview.GapTop);
        Assert.AreEqual(120d, preview.GapHeight);
    }

    [TestMethod]
    public void Every_drop_position_preserves_spacing_and_extent_with_mixed_card_heights()
    {
        double[] heights = [96, 140, 120, 180];
        double[] originalTops = [0, 106, 256, 386];
        var layout = new ProfileReorderLayout(heights, 10);
        for (var source = 0; source < heights.Length; source++)
        for (var destination = 0; destination < heights.Length; destination++)
        {
            var preview = layout.Preview(source, destination);
            var slots = Enumerable.Range(0, heights.Length).Select(index =>
                (Top: index == source ? preview.GapTop : originalTops[index] + preview.Offsets[index], Height: heights[index]))
                .OrderBy(slot => slot.Top).ToArray();
            Assert.AreEqual(0d, slots[0].Top);
            for (var index = 1; index < slots.Length; index++)
                Assert.AreEqual(slots[index - 1].Top + slots[index - 1].Height + 10, slots[index].Top);
            Assert.AreEqual(566d, slots[^1].Top + slots[^1].Height);
            Assert.AreEqual(heights[source], preview.GapHeight);
        }
    }

    [TestMethod]
    public void Drop_target_does_not_oscillate_when_neighbors_shift_or_drag_reverses()
    {
        var layout = new ProfileReorderLayout([120, 120, 120, 120], 10);
        foreach (var center in new[] { 60d, 191d, 321d, 451d, 321d, 191d, 60d })
        {
            var target = layout.Destination(0, center);
            for (var frame = 0; frame < 20; frame++)
            {
                _ = layout.Preview(0, target);
                Assert.AreEqual(target, layout.Destination(0, center));
            }
        }
        Assert.AreEqual(0, layout.Destination(0, 60));
        Assert.AreEqual(1, layout.Destination(0, 191));
        Assert.AreEqual(3, layout.Destination(0, 451));
        Assert.AreEqual(0d, layout.Preview(0, 0).Offsets.Sum());
        Assert.AreEqual(0, new ProfileReorderLayout([120], 10).Destination(0, 500));
    }

    [TestMethod]
    public void Drag_resets_all_preview_transforms_and_draws_the_slot_behind_cards()
    {
        var source = Source("src/DisplayCore.App/MainWindow.ProfileReordering.cs");
        StringAssert.Contains(source, "drag.Layout.Destination");
        StringAssert.Contains(source, "sibling.MoveTo(preview.Offsets[sibling.Index], drag.AnimationsEnabled)");
        StringAssert.Contains(source, "foreach (var sibling in drag.Siblings) sibling.Restore()");
        StringAssert.Contains(source, "_profileDropSlot.Height = preview.GapHeight");
        StringAssert.Contains(source, "_animation?.Stop()");
        StringAssert.Contains(Source("src/DisplayCore.App/MainWindow.xaml"), "Canvas.ZIndex=\"-1\"");
        Assert.IsFalse(source.Contains("others.Select(row => RowTop(row)"));
    }

    [DataTestMethod]
    [DataRow("{\"SchemaVersion\":2,\"ProfileIds\":[]}")]
    [DataRow("{\"SchemaVersion\":1,\"ProfileIds\":null}")]
    [DataRow("{\"SchemaVersion\":1,\"ProfileIds\":[\"00000000-0000-0000-0000-000000000000\"]}")]
    [DataRow("{\"SchemaVersion\":1,\"ProfileIds\":[\"00000000-0000-0000-0000-000000000001\",\"00000000-0000-0000-0000-000000000001\"]}")]
    [DataRow("not json")]
    public async Task Invalid_order_is_rejected_without_overwriting_the_original(string contents)
    {
        using var files = new TemporaryOrder();
        await File.WriteAllTextAsync(files.Path, contents);
        await Assert.ThrowsExceptionAsync<ProfileOrderException>(() => new JsonProfileOrderStore(files.Path).LoadAsync());
        Assert.AreEqual(contents, await File.ReadAllTextAsync(files.Path));
    }

    [TestMethod]
    public async Task Oversized_order_is_rejected()
    {
        using var files = new TemporaryOrder();
        await File.WriteAllTextAsync(files.Path, new string(' ', 65537));
        await Assert.ThrowsExceptionAsync<ProfileOrderException>(() => new JsonProfileOrderStore(files.Path).LoadAsync());
        await Assert.ThrowsExceptionAsync<ProfileOrderException>(() => new JsonProfileOrderStore(files.Path)
            .SaveAsync(Enumerable.Range(0, 1025).Select(_ => Guid.NewGuid()).ToArray()));
    }

    [TestMethod]
    public void Drag_is_handle_only_cancelable_and_keeps_profile_commands_separate()
    {
        var source = Source("src/DisplayCore.App/MainWindow.ProfileReordering.cs");
        StringAssert.Contains(source, "handle.AddHandler(UIElement.PointerPressedEvent");
        StringAssert.Contains(source, "row.Shadow = new ThemeShadow()");
        StringAssert.Contains(source, "VirtualKey.Escape");
        StringAssert.Contains(source, "handle.PointerCaptureLost");
        StringAssert.Contains(source, "handle.PointerCanceled");
        StringAssert.Contains(source, "ProfileListHost.ChangeView");
        StringAssert.Contains(source, "VirtualKey.Up or VirtualKey.Down");
        StringAssert.Contains(source, "if (inside) await MoveProfileAsync");
        StringAssert.Contains(source, "_profileOrder.MoveAsync");
        Assert.IsFalse(source.Contains("ApplyProfileClicked"));
        Assert.IsFalse(source.Contains("DeleteProfileClicked"));
        StringAssert.Contains(Source("src/DisplayCore.App/MainWindow.Editors.cs"), "_profileOrder?.Order(defaultOrder");
        StringAssert.Contains(Source("src/DisplayCore.App/MainWindow.xaml"), "ProfileReorderOverlay\" IsHitTestVisible=\"False\"");
    }

    private static string Source(string relative)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(System.IO.Path.Combine(folder.FullName, "DisplayCore.sln")))
                return File.ReadAllText(System.IO.Path.Combine(folder.FullName, relative));
        throw new InvalidOperationException("Source checkout was not found.");
    }

    private sealed class MemoryOrderStore : IProfileOrderStore
    {
        public bool Fail { get; set; }
        public int Writes { get; private set; }
        public Task<IReadOnlyList<Guid>> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Guid>>([]);
        public Task SaveAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default)
        {
            if (Fail) throw new ProfileOrderException("Save failed.");
            Writes++;
            return Task.CompletedTask;
        }
    }

    private sealed class TemporaryOrder : IDisposable
    {
        public string Directory { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DisplayCore-order-tests", Guid.NewGuid().ToString("N"));
        public string Path => System.IO.Path.Combine(Directory, "profile-order.json");
        public TemporaryOrder() => System.IO.Directory.CreateDirectory(Directory);
        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
