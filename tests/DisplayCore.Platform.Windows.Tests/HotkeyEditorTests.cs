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
    public async Task Availability_probe_uses_native_registration_without_persisting_a_binding()
    {
        var profile = Guid.NewGuid();
        var store = new Store();
        var registrar = new Registrar();
        using var service = new HotkeyService(store, registrar);
        await service.InitializeAsync([profile]);
        var candidate = ApplyBinding(profile, 0x48);

        var result = await service.CheckAvailabilityAsync(candidate);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(0, service.Bindings.Count);
        Assert.AreEqual(0, store.Items.Count);
        Assert.AreEqual(0, registrar.Items.Count);
        CollectionAssert.Contains(registrar.Unregistered, candidate);
    }

    [TestMethod]
    public async Task Availability_probe_reports_conflict_without_changing_existing_binding()
    {
        var profile = Guid.NewGuid();
        var store = new Store();
        var registrar = new Registrar();
        using var service = new HotkeyService(store, registrar);
        await service.InitializeAsync([profile]);
        var existing = ApplyBinding(profile, 0x49);
        await service.SetBindingAsync(existing);

        var result = await service.CheckAvailabilityAsync(
            ApplyBinding(profile, 0x49) with { Id = Guid.NewGuid() });

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(existing, service.Bindings.Single());
        Assert.AreEqual(existing, store.Items.Single());
        Assert.AreEqual(existing, registrar.Items.Single());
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
    public void Profile_context_selects_apply_binding_by_exact_profile_identity_only()
    {
        var profile = Guid.NewGuid();
        var sameNameButDifferentIdentity = Guid.NewGuid();
        var expected = ApplyBinding(profile, 0x45);
        var unrelated = ApplyBinding(sameNameButDifferentIdentity, 0x46);
        var global = Binding(0x47);

        var result = HotkeyNavigation.ApplyBindingsForProfile([unrelated, global, expected], profile);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(expected, result.Single());
    }

    [TestMethod]
    public void Legacy_global_actions_remain_distinct_from_profile_specific_bindings()
    {
        Assert.IsFalse(HotkeyNavigation.IsGlobalAction(HotkeyAction.ApplyProfile));
        foreach (var action in Enum.GetValues<HotkeyAction>().Where(action => action != HotkeyAction.ApplyProfile))
            Assert.IsTrue(HotkeyNavigation.IsGlobalAction(action));
    }

    [TestMethod]
    public void Registration_failure_presentation_is_friendly()
    {
        var availability = new HotkeyAvailability(HotkeyAvailabilityKind.RegistrationFailure);
        Assert.AreEqual("Shortcut wasn't registered", HotkeyNavigation.AvailabilityTitle(availability));
        Assert.AreEqual("Windows couldn't register this shortcut. Try again.",
            HotkeyNavigation.AvailabilityMessage(Binding(0x75), availability, _ => null));
    }

    [TestMethod]
    public void New_profile_hotkey_presentation_moves_from_optional_empty_state_to_keycaps_and_clear()
    {
        var profile = Guid.NewGuid();
        var captured = ApplyBinding(profile, 0x78);

        Assert.AreEqual("Press a shortcut", HotkeyNavigation.CaptureText(null));
        Assert.IsFalse(HotkeyNavigation.HasShortcut(null));
        Assert.AreEqual("Ctrl + Alt + F9", HotkeyNavigation.CaptureText(captured));
        Assert.IsTrue(HotkeyNavigation.HasShortcut(captured));
        Assert.AreEqual("Press a shortcut", HotkeyNavigation.CaptureText(null));
    }

    [TestMethod]
    public void Edit_profile_hotkey_presentation_uses_set_change_and_persisted_remove_states()
    {
        var existing = ApplyBinding(Guid.NewGuid(), 0x79);

        Assert.AreEqual("Set", HotkeyNavigation.EditorActionLabel(null));
        Assert.AreEqual("Change", HotkeyNavigation.EditorActionLabel(existing));
        Assert.IsTrue(HotkeyNavigation.HasShortcut(existing));
        Assert.AreEqual("Set", HotkeyNavigation.EditorActionLabel(null));
        Assert.IsFalse(HotkeyNavigation.HasShortcut(null));
    }

    [TestMethod]
    public async Task Availability_distinguishes_available_internal_external_invalid_and_registration_failure()
    {
        var laptop = Guid.NewGuid();
        var odyssey = Guid.NewGuid();
        var store = new Store();
        var registrar = new Registrar();
        using var service = new HotkeyService(store, registrar);
        await service.InitializeAsync([laptop, odyssey]);
        var owner = ApplyBinding(laptop, 0x75);
        await service.SetBindingAsync(owner);

        var available = await service.CheckAvailabilityAsync(ApplyBinding(odyssey, 0x76));
        Assert.AreEqual(HotkeyAvailabilityKind.Available, available.Availability.Kind);

        var internalConflict = await service.CheckAvailabilityAsync(ApplyBinding(odyssey, 0x75));
        Assert.AreEqual(HotkeyAvailabilityKind.InternalConflict, internalConflict.Availability.Kind);
        Assert.AreEqual(owner.Id, internalConflict.Availability.OwningBindingId);
        Assert.AreEqual(laptop, internalConflict.Availability.OwningProfileId);
        Assert.AreEqual(HotkeyAction.ApplyProfile, internalConflict.Availability.OwningAction);

        registrar.Results.Enqueue(new(false, "occupied", NativeHotkeyFailureKind.ExternalConflict));
        var external = await service.CheckAvailabilityAsync(ApplyBinding(odyssey, 0x77));
        Assert.AreEqual(HotkeyAvailabilityKind.ExternalConflict, external.Availability.Kind);
        Assert.IsFalse(HotkeyNavigation.CanReplace(external.Availability));
        Assert.IsTrue(HotkeyNavigation.CanRetry(external.Availability));
        Assert.AreEqual("Shortcut unavailable", HotkeyNavigation.AvailabilityTitle(external.Availability));
        Assert.AreEqual("Ctrl + Alt + F8 is already registered by another application or Windows.",
            HotkeyNavigation.AvailabilityMessage(ApplyBinding(odyssey, 0x77),
                external.Availability, _ => null));

        var invalid = await service.CheckAvailabilityAsync(
            ApplyBinding(odyssey, 0x78) with { Modifiers = HotkeyModifiers.None });
        Assert.AreEqual(HotkeyAvailabilityKind.InvalidShortcut, invalid.Availability.Kind);

        registrar.Results.Enqueue(new(false, "native failure"));
        var registrationFailure = await service.CheckAvailabilityAsync(ApplyBinding(odyssey, 0x79));
        Assert.AreEqual(HotkeyAvailabilityKind.RegistrationFailure,
            registrationFailure.Availability.Kind);
    }

    [TestMethod]
    public async Task Same_binding_does_not_conflict_with_itself_or_repeat_native_registration()
    {
        var profile = Guid.NewGuid();
        var registrar = new Registrar();
        using var service = new HotkeyService(new Store(), registrar);
        await service.InitializeAsync([profile]);
        var binding = ApplyBinding(profile, 0x41);
        await service.SetBindingAsync(binding);
        var registerCalls = registrar.RegisterCalls;

        var unchanged = await service.CheckAvailabilityAsync(binding);

        Assert.IsTrue(unchanged.Succeeded);
        Assert.AreEqual(registerCalls, registrar.RegisterCalls,
            "An active binding must not probe native registration against itself.");
    }

    [TestMethod]
    public void Internal_conflict_identifies_friendly_profile_owner_without_exposing_ids()
    {
        var laptop = Guid.NewGuid();
        var owner = ApplyBinding(laptop, 0x74);
        var availability = new HotkeyAvailability(HotkeyAvailabilityKind.InternalConflict,
            owner.Id, owner.ProfileId, owner.Action);

        var message = HotkeyNavigation.AvailabilityMessage(
            ApplyBinding(Guid.NewGuid(), 0x74), availability,
            id => id == laptop ? "Laptop" : null);

        Assert.AreEqual("Ctrl + Alt + F5 is currently used by “Laptop”.", message);
        Assert.IsTrue(HotkeyNavigation.CanReplace(availability));
        Assert.IsFalse(message.Contains(laptop.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task Replace_assignment_moves_exact_binding_owner_transactionally()
    {
        var laptop = Guid.NewGuid();
        var odyssey = Guid.NewGuid();
        var store = new Store();
        var registrar = new Registrar();
        using var service = new HotkeyService(store, registrar);
        await service.InitializeAsync([laptop, odyssey]);
        var owner = ApplyBinding(laptop, 0x75);
        var targetOld = ApplyBinding(odyssey, 0x76);
        await service.SetBindingAsync(owner);
        await service.SetBindingAsync(targetOld);
        var replacement = targetOld with { VirtualKey = owner.VirtualKey };

        var result = await service.ReplaceBindingAsync(replacement, owner.Id);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(replacement, service.Bindings.Single());
        CollectionAssert.AreEquivalent(new[] { replacement }, store.Items.ToArray());
        CollectionAssert.AreEquivalent(new[] { replacement }, registrar.Items.ToArray());
    }

    [TestMethod]
    public async Task Native_replacement_failure_restores_original_owner_and_leaves_target_unchanged()
    {
        var laptop = Guid.NewGuid();
        var odyssey = Guid.NewGuid();
        var store = new Store();
        var registrar = new Registrar();
        using var service = new HotkeyService(store, registrar);
        await service.InitializeAsync([laptop, odyssey]);
        var owner = ApplyBinding(laptop, 0x75);
        var targetOld = ApplyBinding(odyssey, 0x76);
        await service.SetBindingAsync(owner);
        await service.SetBindingAsync(targetOld);
        registrar.Results.Enqueue(new(false, "occupied", NativeHotkeyFailureKind.ExternalConflict));

        var result = await service.ReplaceBindingAsync(
            targetOld with { VirtualKey = owner.VirtualKey }, owner.Id);

        Assert.AreEqual(HotkeyAvailabilityKind.ExternalConflict, result.Availability.Kind);
        CollectionAssert.AreEquivalent(new[] { owner, targetOld }, service.Bindings.ToArray());
        CollectionAssert.AreEquivalent(new[] { owner, targetOld }, store.Items.ToArray());
        CollectionAssert.AreEquivalent(new[] { owner, targetOld }, registrar.Items.ToArray());
    }

    [TestMethod]
    public async Task Replacement_persistence_failure_restores_native_and_persisted_original_state()
    {
        var laptop = Guid.NewGuid();
        var odyssey = Guid.NewGuid();
        var store = new Store();
        var registrar = new Registrar();
        using var service = new HotkeyService(store, registrar);
        await service.InitializeAsync([laptop, odyssey]);
        var owner = ApplyBinding(laptop, 0x75);
        var targetOld = ApplyBinding(odyssey, 0x76);
        await service.SetBindingAsync(owner);
        await service.SetBindingAsync(targetOld);
        store.Fail = true;

        await Assert.ThrowsExceptionAsync<IOException>(() => service.ReplaceBindingAsync(
            targetOld with { VirtualKey = owner.VirtualKey }, owner.Id));

        CollectionAssert.AreEquivalent(new[] { owner, targetOld }, service.Bindings.ToArray());
        CollectionAssert.AreEquivalent(new[] { owner, targetOld }, store.Items.ToArray());
        CollectionAssert.AreEquivalent(new[] { owner, targetOld }, registrar.Items.ToArray());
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
        public Queue<HotkeyRegistrationResult> Results = [];
        public int RegisterCalls;
        public event EventHandler<ProfileHotkeyEventArgs>? Pressed;
        public void Raise(Guid id) => Pressed?.Invoke(this, new(id));
        public HotkeyRegistrationResult Register(ProfileHotkeyBinding binding)
        {
            RegisterCalls++;
            if (Results.TryDequeue(out var result) && !result.Succeeded) return result;
            if (Refuse) return new(false, "Conflict");
            if (!Items.Contains(binding)) Items.Add(binding);
            return new(true);
        }
        public void Unregister(ProfileHotkeyBinding binding) { Unregistered.Add(binding); Items.Remove(binding); }
        public void Clear() => Items.Clear(); public void Dispose() => Clear();
    }
}
