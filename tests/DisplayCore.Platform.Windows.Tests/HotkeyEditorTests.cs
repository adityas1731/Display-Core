using DisplayCore.Application.Hotkeys;
using DisplayCore.Core.Profiles;
using DisplayCore.Platform.Windows.Persistence;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class HotkeyEditorTests
{
    private static ProfileHotkeyBinding Binding(uint key = 0x41) => new(Guid.Empty, HotkeyModifiers.Control | HotkeyModifiers.Alt, key)
        { Id = Guid.NewGuid(), Action = HotkeyAction.OpenWallpapers };
    private static ProfileHotkeyBinding ApplyBinding(Guid profile, uint key) =>
        new(profile, HotkeyModifiers.Control | HotkeyModifiers.Alt, key)
        { Id = Guid.NewGuid(), Action = HotkeyAction.ApplyProfile };
    [TestMethod]
    public async Task Recording_suppresses_existing_hotkey_actions_then_restores_dispatch()
    {
        var registrar = new Registrar(); using var service = new HotkeyService(new Store(), registrar);
        await service.InitializeAsync([]); var binding = Binding(); await service.SetBindingAsync(binding);
        var calls = 0; service.Pressed += (_, _) => calls++;
        service.IsCapturing = true; registrar.Raise(binding.Id); Assert.AreEqual(0, calls);
        service.IsCapturing = false; registrar.Raise(binding.Id); Assert.AreEqual(1, calls);
    }
    [TestMethod]
    public async Task Failed_edit_preserves_old_registration_and_persisted_binding()
    {
        var store = new Store(); var registrar = new Registrar(); using var service = new HotkeyService(store, registrar);
        await service.InitializeAsync([]); var old = Binding(); await service.SetBindingAsync(old);
        registrar.Refuse = true;
        var result = await service.SetBindingAsync(old with { VirtualKey = 0x42 });
        Assert.IsFalse(result.Succeeded); Assert.AreEqual(old, service.Bindings.Single());
        Assert.AreEqual(old, store.Items.Single()); Assert.AreEqual(old, registrar.Items.Single());
        Assert.AreEqual(HotkeyStatus.Active, service.Status(old.Id));
    }
    [TestMethod]
    public async Task Persistence_failure_removes_candidate_and_preserves_old_registration()
    {
        var store = new Store(); var registrar = new Registrar(); using var service = new HotkeyService(store, registrar);
        await service.InitializeAsync([]); var old = Binding(); await service.SetBindingAsync(old); store.Fail = true;
        await Assert.ThrowsExceptionAsync<IOException>(() => service.SetBindingAsync(old with { VirtualKey = 0x42 }));
        Assert.AreEqual(old, registrar.Items.Single()); Assert.AreEqual(old, service.Bindings.Single());
    }
    [TestMethod]
    public async Task Successful_edit_replaces_old_and_shutdown_unregisters_all()
    {
        var store = new Store(); var registrar = new Registrar(); var service = new HotkeyService(store, registrar);
        await service.InitializeAsync([]); var old = Binding(); await service.SetBindingAsync(old);
        var updated = old with { VirtualKey = 0x42 }; await service.SetBindingAsync(updated);
        Assert.AreEqual(updated, registrar.Items.Single()); Assert.AreEqual(updated, store.Items.Single());
        service.Dispose(); Assert.AreEqual(0, registrar.Items.Count);
    }

    [TestMethod]
    public async Task Removing_profile_dependencies_unregisters_all_exact_bindings_and_retains_unrelated_actions()
    {
        var deleted = Guid.NewGuid(); var retained = Guid.NewGuid();
        var store = new Store(); var registrar = new Registrar();
        using var service = new HotkeyService(store, registrar);
        await service.InitializeAsync([deleted, retained]);
        var first = ApplyBinding(deleted, 0x31); var second = ApplyBinding(deleted, 0x32);
        var otherProfile = ApplyBinding(retained, 0x33);
        var navigation = Binding(0x34) with { Action = HotkeyAction.NextProfile };
        await service.SetBindingAsync(first); await service.SetBindingAsync(second);
        await service.SetBindingAsync(otherProfile); await service.SetBindingAsync(navigation);

        Assert.AreEqual(2, service.CountForProfile(deleted));
        await service.RemoveForProfileAsync(deleted);

        CollectionAssert.AreEquivalent(new[] { otherProfile, navigation }, service.Bindings.ToArray());
        CollectionAssert.AreEquivalent(new[] { otherProfile, navigation }, store.Items.ToArray());
        CollectionAssert.AreEquivalent(new[] { first, second }, registrar.Unregistered.ToArray());
        Assert.IsFalse(registrar.Items.Contains(first));
        Assert.IsFalse(registrar.Items.Contains(second));
    }

    [TestMethod]
    public async Task Profile_dependency_removal_survives_restart_without_orphan_warning()
    {
        var deleted = Guid.NewGuid(); var store = new Store();
        using (var service = new HotkeyService(store, new Registrar()))
        {
            await service.InitializeAsync([deleted]);
            await service.SetBindingAsync(ApplyBinding(deleted, 0x35));
            await service.RemoveForProfileAsync(deleted);
        }

        using var restarted = new HotkeyService(store, new Registrar());
        var result = await restarted.InitializeAsync([]);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(0, restarted.Bindings.Count);
    }

    [TestMethod]
    public async Task Canceled_profile_dependency_removal_changes_nothing()
    {
        var profile = Guid.NewGuid(); var store = new Store(); var registrar = new Registrar();
        using var service = new HotkeyService(store, registrar);
        await service.InitializeAsync([profile]);
        var binding = ApplyBinding(profile, 0x36); await service.SetBindingAsync(binding);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();

        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() =>
            service.RemoveForProfileAsync(profile, cancellation.Token));

        Assert.AreEqual(binding, service.Bindings.Single());
        Assert.AreEqual(binding, store.Items.Single());
        Assert.AreEqual(binding, registrar.Items.Single());
    }
    [DataTestMethod]
    [DataRow(HotkeyAction.OpenDisplayCore)][DataRow(HotkeyAction.OpenWallpapers)]
    [DataRow(HotkeyAction.NextProfile)][DataRow(HotkeyAction.PreviousProfile)]
    public async Task Action_binding_routes_registered_action(HotkeyAction action)
    {
        var registrar = new Registrar(); using var service = new HotkeyService(new Store(), registrar);
        await service.InitializeAsync([]); var binding = Binding() with { Action = action };
        await service.SetBindingAsync(binding);
        ProfileHotkeyEventArgs? raised = null; service.Pressed += (_, args) => raised = args;
        registrar.Raise(binding.Id); Assert.AreEqual(action, raised!.Action);
    }
    [TestMethod]
    public void Next_previous_order_is_deterministic_and_wraps()
    {
        var a = new DisplayProfile(Guid.NewGuid(), "Alpha", [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var z = a with { Id = Guid.NewGuid(), Name = "Zulu" };
        Assert.AreEqual(a.Id, HotkeyNavigation.Step([z, a], z.Id, 1));
        Assert.AreEqual(z.Id, HotkeyNavigation.Step([z, a], a.Id, -1));
        Assert.IsNull(HotkeyNavigation.Step([], null, 1));
    }
    [TestMethod]
    public async Task Action_schema_roundtrip_and_legacy_profile_migration()
    {
        var dir = Path.Combine(Path.GetTempPath(), "DisplayCore-hotkey-" + Guid.NewGuid()); var path = Path.Combine(dir, "hotkeys.json");
        Directory.CreateDirectory(dir);
        try
        {
            var store = new JsonHotkeyStore(path); var binding = Binding(); await store.SaveAsync([binding]);
            Assert.AreEqual(binding, (await store.LoadAsync()).Single());
            var id = Guid.NewGuid();
            await File.WriteAllTextAsync(path, $$"""{"SchemaVersion":1,"Bindings":[{"ProfileId":"{{id}}","Modifiers":3,"VirtualKey":49}]}""");
            var legacy = (await store.LoadAsync()).Single(); Assert.AreEqual(id, legacy.Id);
            Assert.AreEqual(HotkeyAction.ApplyProfile, legacy.Action);
        }
        finally { Directory.Delete(dir, true); }
    }
    [DataTestMethod]
    [DataRow(0u)][DataRow(0x10u)][DataRow(0x11u)][DataRow(0x09u)]
    public void Incomplete_or_navigation_gesture_rejected(uint key) => Assert.ThrowsException<HotkeyConfigurationException>(() => HotkeyService.Validate(Binding(key)));
    private sealed class Store : IHotkeyStore
    {
        public IReadOnlyList<ProfileHotkeyBinding> Items = []; public bool Fail;
        public Task<IReadOnlyList<ProfileHotkeyBinding>> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Items);
        public Task SaveAsync(IReadOnlyList<ProfileHotkeyBinding> bindings, CancellationToken cancellationToken = default)
        { if (Fail) throw new IOException(); Items = bindings; return Task.CompletedTask; }
    }
    private sealed class Registrar : IGlobalHotkeyRegistrar
    {
        public List<ProfileHotkeyBinding> Items = []; public bool Refuse;
        public List<ProfileHotkeyBinding> Unregistered = [];
        public event EventHandler<ProfileHotkeyEventArgs>? Pressed;
        public void Raise(Guid id) => Pressed?.Invoke(this, new(id));
        public HotkeyRegistrationResult Register(ProfileHotkeyBinding binding)
        { if (Refuse) return new(false, "Conflict"); if (!Items.Contains(binding)) Items.Add(binding); return new(true); }
        public void Unregister(ProfileHotkeyBinding binding) { Unregistered.Add(binding); Items.Remove(binding); }
        public void Clear() => Items.Clear(); public void Dispose() => Clear();
    }
}
