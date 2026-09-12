using DisplayCore.Application.Background;
using DisplayCore.Application.Hotkeys;
using DisplayCore.Application.Profiles;
using DisplayCore.Application.Startup;
using DisplayCore.Application.Tray;
using DisplayCore.Core.Profiles;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class BackgroundUtilityTests
{
    [DataTestMethod]
    [DataRow(HotkeyAction.OpenDisplayCore)]
    [DataRow(HotkeyAction.OpenWallpapers)]
    public async Task Open_actions_route_to_window_without_profile_mutation(HotkeyAction action)
    {
        var profile = Profile(); var profiles = new Profiles(profile, Applied()); var registrar = new Registrar();
        var binding = new ProfileHotkeyBinding(Guid.Empty, HotkeyModifiers.Control, 0x48) { Id = Guid.NewGuid(), Action = action };
        var hotkeys = new HotkeyService(new HotkeyStore { Items = [binding] }, registrar); var window = new Window();
        using var controller = new BackgroundUtilityController(profiles, new(profiles), new Tray(), new Startup(), hotkeys,
            new Dispatcher(), window, () => { });
        await controller.InitializeAsync(); registrar.Raise(binding.Id);
        Assert.AreEqual(action == HotkeyAction.OpenWallpapers ? 1 : 0, window.WallpaperOpens);
        Assert.AreEqual(action == HotkeyAction.OpenDisplayCore ? 1 : 0, window.Opens);
        Assert.AreEqual(0, profiles.ApplyCalls);
    }
    [TestMethod]
    public async Task Tray_profile_command_uses_shared_application_profile_service()
    {
        var fixture = await Fixture.CreateAsync(Applied());

        fixture.Tray.RaiseProfile(fixture.Profile.Id);
        await WaitForAsync(() => fixture.Profiles.ApplyCalls == 1);

        Assert.AreEqual(fixture.Profile.Id, fixture.Profiles.LastAppliedId);
        Assert.AreEqual(fixture.Profile.Id, fixture.Tray.State!.LastAppliedProfileId);
        Assert.AreEqual(0, fixture.Tray.Notifications.Count);
        fixture.Dispose();
    }

    [TestMethod]
    public async Task Hotkey_profile_command_uses_the_same_transactional_service_path()
    {
        var fixture = await Fixture.CreateAsync(Applied(), configureHotkey: true);

        fixture.Registrar.Raise(fixture.Profile.Id);
        await WaitForAsync(() => fixture.Profiles.ApplyCalls == 1);

        Assert.AreEqual(fixture.Profile.Id, fixture.Profiles.LastAppliedId);
        fixture.Dispose();
    }

    [TestMethod]
    public async Task RolledBack_shows_previous_layout_restored_feedback()
    {
        var fixture = await Fixture.CreateAsync(new(ProfileApplyStatus.RolledBack, ["fixture"], true, true, true, true));

        fixture.Tray.RaiseProfile(fixture.Profile.Id);
        await WaitForAsync(() => fixture.Tray.Notifications.Count == 1);

        var notification = fixture.Tray.Notifications.Single();
        Assert.AreEqual(UserNotificationSeverity.Warning, notification.Severity);
        StringAssert.Contains(notification.Message, "previous display layout was restored");
        fixture.Dispose();
    }

    [TestMethod]
    public async Task RollbackFailed_shows_uncertain_topology_feedback()
    {
        var fixture = await Fixture.CreateAsync(new(ProfileApplyStatus.RollbackFailed, ["fixture"], true, true, false, false));

        fixture.Tray.RaiseProfile(fixture.Profile.Id);
        await WaitForAsync(() => fixture.Tray.Notifications.Count == 1);

        var notification = fixture.Tray.Notifications.Single();
        Assert.AreEqual(UserNotificationSeverity.Error, notification.Severity);
        Assert.AreEqual("DisplayCore couldn't verify the final layout. Check Diagnostics for details.",
            notification.Message);
        fixture.Dispose();
    }

    [TestMethod]
    public async Task Repeated_tray_click_does_not_start_a_second_transaction()
    {
        var completion = new TaskCompletionSource<ProfileApplyResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fixture = await Fixture.CreateAsync(Applied());
        fixture.Profiles.ApplyOverride = completion.Task;

        fixture.Tray.RaiseProfile(fixture.Profile.Id);
        fixture.Tray.RaiseProfile(fixture.Profile.Id);
        await WaitForAsync(() => fixture.Profiles.ApplyCalls == 1);

        Assert.AreEqual(1, fixture.Profiles.ApplyCalls);
        completion.SetResult(Applied());
        await WaitForAsync(() => fixture.Tray.State?.ProfileApplyBusy == false);
        fixture.Dispose();
    }

    [TestMethod]
    public async Task Logger_failures_do_not_change_tray_or_profile_correctness()
    {
        var profile = Profile();
        var profiles = new Profiles(profile, Applied());
        var tray = new Tray();
        var registrar = new Registrar();
        var hotkeys = new HotkeyService(new HotkeyStore(), registrar, new ThrowingLogger<HotkeyService>());
        var commands = new ProfileCommandService(profiles, new ThrowingLogger<ProfileCommandService>());
        using var controller = new BackgroundUtilityController(profiles, commands, tray, new Startup(), hotkeys,
            new Dispatcher(), new Window(), () => { }, new ThrowingLogger<BackgroundUtilityController>());
        await controller.InitializeAsync();

        tray.RaiseProfile(profile.Id);
        await WaitForAsync(() => profiles.ApplyCalls == 1);

        Assert.AreEqual(profile.Id, tray.State!.LastAppliedProfileId);
    }

    [TestMethod]
    public async Task Settings_startup_change_updates_registration_and_tray_state()
    {
        var profile = Profile();
        var profiles = new Profiles(profile, Applied());
        var tray = new Tray();
        var startup = new Startup();
        using var controller = new BackgroundUtilityController(profiles, new(profiles), tray, startup,
            new HotkeyService(new HotkeyStore(), new Registrar()), new Dispatcher(), new Window(), () => { });
        await controller.InitializeAsync();

        var result = await controller.SetStartupEnabledAsync(true);

        Assert.IsTrue(result.Succeeded);
        Assert.IsTrue(startup.Enabled);
        Assert.IsTrue(controller.StartupEnabled);
        Assert.IsTrue(tray.State!.StartWithWindows);
    }

    [TestMethod]
    public async Task Settings_startup_failure_preserves_previous_state()
    {
        var profile = Profile();
        var profiles = new Profiles(profile, Applied());
        var tray = new Tray();
        var startup = new Startup { ThrowOnSet = true };
        using var controller = new BackgroundUtilityController(profiles, new(profiles), tray, startup,
            new HotkeyService(new HotkeyStore(), new Registrar()), new Dispatcher(), new Window(), () => { });
        await controller.InitializeAsync();

        var result = await controller.SetStartupEnabledAsync(true);

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(result.Enabled);
        Assert.IsFalse(controller.StartupEnabled);
        Assert.AreEqual(UserNotificationSeverity.Error, tray.Notifications.Single().Severity);
    }

    private static ProfileApplyResult Applied() =>
        new(ProfileApplyStatus.Applied, ["verified"], FinalTopologyVerified: true);

    private static DisplayProfile Profile()
    {
        var now = DateTimeOffset.UtcNow;
        return new(Guid.NewGuid(), "Fixture profile", [], now, now);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var expires = DateTime.UtcNow.AddSeconds(2);
        while (!condition())
        {
            if (DateTime.UtcNow >= expires) Assert.Fail("Timed out waiting for background command completion.");
            await Task.Delay(10);
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly BackgroundUtilityController _controller;
        public DisplayProfile Profile { get; }
        public Profiles Profiles { get; }
        public Tray Tray { get; }
        public Registrar Registrar { get; }

        private Fixture(DisplayProfile profile, Profiles profiles, Tray tray, Registrar registrar,
            BackgroundUtilityController controller)
        { Profile = profile; Profiles = profiles; Tray = tray; Registrar = registrar; _controller = controller; }

        public static async Task<Fixture> CreateAsync(ProfileApplyResult result, bool configureHotkey = false)
        {
            var profile = BackgroundUtilityTests.Profile();
            var profiles = new Profiles(profile, result);
            var tray = new Tray();
            var registrar = new Registrar();
            var binding = configureHotkey
                ? new[] { new ProfileHotkeyBinding(profile.Id, HotkeyModifiers.Control, 0x31) }
                : [];
            var hotkeys = new HotkeyService(new HotkeyStore { Items = binding }, registrar);
            var controller = new BackgroundUtilityController(profiles, new(profiles), tray, new Startup(), hotkeys,
                new Dispatcher(), new Window(), () => { });
            await controller.InitializeAsync();
            return new(profile, profiles, tray, registrar, controller);
        }

        public void Dispose() => _controller.Dispose();
    }

    private sealed class Profiles(DisplayProfile profile, ProfileApplyResult result) : IDisplayProfileService
    {
        public int ApplyCalls;
        public Guid? LastAppliedId;
        public Task<ProfileApplyResult>? ApplyOverride;
        public Task<IReadOnlyList<DisplayProfile>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DisplayProfile>>([profile]);
        public Task<DisplayProfile> CaptureAsync(string name, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ProfileApplyResult> ApplyAsync(Guid id, CancellationToken cancellationToken = default)
        { ApplyCalls++; LastAppliedId = id; return ApplyOverride ?? Task.FromResult(result); }
    }

    private sealed class Tray : ITrayIcon
    {
        public event EventHandler? OpenRequested { add { } remove { } }
        public event EventHandler? ExitRequested { add { } remove { } }
        public event EventHandler? StartupToggleRequested { add { } remove { } }
        public event EventHandler<TrayProfileEventArgs>? ProfileRequested;
        public TrayState? State;
        public List<(string Title, string Message, UserNotificationSeverity Severity)> Notifications { get; } = [];
        public void Update(TrayState state) => State = state;
        public void ShowNotification(string title, string message, UserNotificationSeverity severity) =>
            Notifications.Add((title, message, severity));
        public void RaiseProfile(Guid id) => ProfileRequested?.Invoke(this, new(id));
        public void Dispose() { }
    }

    private sealed class Registrar : IGlobalHotkeyRegistrar
    {
        public event EventHandler<ProfileHotkeyEventArgs>? Pressed;
        public HotkeyRegistrationResult Register(ProfileHotkeyBinding binding) => new(true);
        public void Clear() { }
        public void Dispose() { }
        public void Raise(Guid id) => Pressed?.Invoke(this, new(id));
    }

    private sealed class HotkeyStore : IHotkeyStore
    {
        public IReadOnlyList<ProfileHotkeyBinding> Items = [];
        public Task<IReadOnlyList<ProfileHotkeyBinding>> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Items);
        public Task SaveAsync(IReadOnlyList<ProfileHotkeyBinding> bindings,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class Startup : IStartupRegistration
    {
        public bool Enabled;
        public bool ThrowOnSet;
        public bool IsEnabled() => Enabled;
        public void SetEnabled(bool enabled)
        {
            if (ThrowOnSet) throw new InvalidOperationException("fixture");
            Enabled = enabled;
        }
    }

    private sealed class Dispatcher : IUiDispatcher
    {
        public bool TryEnqueue(Action action) { action(); return true; }
    }

    private sealed class Window : IBackgroundWindow
    {
        public int Opens, WallpaperOpens;
        public void ShowAndActivate() => Opens++;
        public void OpenWallpapers() => WallpaperOpens++;
        public void Hide() { }
        public void CloseForExit() { }
    }

    private sealed class ThrowingLogger<T> : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => throw new InvalidOperationException();
        public bool IsEnabled(LogLevel logLevel) => throw new InvalidOperationException();
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => throw new InvalidOperationException();
    }
}
