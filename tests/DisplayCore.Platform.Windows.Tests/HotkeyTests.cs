using DisplayCore.Application.Hotkeys;
using DisplayCore.Platform.Windows.Persistence;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class HotkeyTests
{
    [TestMethod]
    public async Task Json_store_round_trips_profile_guid_and_gesture()
    {
        var directory = Path.Combine(Path.GetTempPath(), "DisplayCore-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "hotkeys.json");
        try
        {
            var expected = new ProfileHotkeyBinding(Guid.NewGuid(),
                HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x31);
            var store = new JsonHotkeyStore(path);

            await store.SaveAsync([expected]);
            var actual = (await store.LoadAsync()).Single();

            Assert.AreEqual(expected, actual);
            StringAssert.Contains(await File.ReadAllTextAsync(path), expected.ProfileId.ToString());
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task Duplicate_gesture_is_rejected_before_persistence()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var store = new Store();
        using var service = new HotkeyService(store, new Registrar());
        await service.InitializeAsync([first, second]);
        var owner = new ProfileHotkeyBinding(first, HotkeyModifiers.Control, 0x31);
        await service.SetBindingAsync(owner);

        var result = await service.SetBindingAsync(
            new(second, HotkeyModifiers.Control, 0x31));

        Assert.AreEqual(HotkeyAvailabilityKind.InternalConflict, result.Availability.Kind);
        Assert.AreEqual(owner.Id, result.Availability.OwningBindingId);
        Assert.AreEqual(1, store.Items.Count);
        Assert.AreEqual(first, store.Items.Single().ProfileId);
    }

    [TestMethod]
    public async Task Deleted_profile_binding_is_removed_once_and_not_registered()
    {
        var deleted = Guid.NewGuid();
        var registrar = new Registrar();
        var store = new Store { Items = [new(deleted, HotkeyModifiers.Alt, 0x32)] };
        using var service = new HotkeyService(store, registrar);

        var result = await service.InitializeAsync([Guid.NewGuid()]);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(0, registrar.RegisterCalls);
        Assert.AreEqual(0, service.Bindings.Count);
        Assert.AreEqual(0, store.Items.Count);
        Assert.AreEqual(1, result.Warnings.Count);

        var second = await service.RefreshProfilesAsync([Guid.NewGuid()]);
        Assert.IsTrue(second.Succeeded);
    }

    [TestMethod]
    public async Task Native_registration_failure_is_reported_without_losing_binding()
    {
        var profile = Guid.NewGuid();
        var registrar = new Registrar { Result = new(false, "gesture already in use") };
        using var service = new HotkeyService(
            new Store { Items = [new(profile, HotkeyModifiers.Windows, 0x33)] }, registrar);

        var result = await service.InitializeAsync([profile]);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("A saved shortcut could not be registered.", result.Warnings.Single());
        Assert.IsFalse(result.Warnings.Single().Contains(profile.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(profile, service.Bindings.Single().ProfileId);
    }

    private sealed class Store : IHotkeyStore
    {
        public IReadOnlyList<ProfileHotkeyBinding> Items = [];
        public Task<IReadOnlyList<ProfileHotkeyBinding>> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Items);
        public Task SaveAsync(IReadOnlyList<ProfileHotkeyBinding> bindings,
            CancellationToken cancellationToken = default)
        { Items = bindings.ToArray(); return Task.CompletedTask; }
    }

    private sealed class Registrar : IGlobalHotkeyRegistrar
    {
        public event EventHandler<ProfileHotkeyEventArgs>? Pressed;
        public HotkeyRegistrationResult Result = new(true);
        public int RegisterCalls;
        public HotkeyRegistrationResult Register(ProfileHotkeyBinding binding) { RegisterCalls++; return Result; }
        public void Clear() { }
        public void Dispose() { }
        public void Raise(Guid id) => Pressed?.Invoke(this, new(id));
    }
}
