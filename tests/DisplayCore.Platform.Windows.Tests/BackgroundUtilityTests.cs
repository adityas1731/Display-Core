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
    public async Task Tray_restore_all_displays_works_without_saved_profiles()
    {
        var tray = new Tray();
        var recovery = new Recovery();
        var window = new Window();
        using var controller = new BackgroundUtilityController(new EmptyProfiles(),
            new ProfileCommandService(new EmptyProfiles()), tray, new Startup(),
            new HotkeyService(new HotkeyStore(), new Registrar()), new Dispatcher(), window, () => { },
            displayRecovery: recovery);
        await controller.InitializeAsync();

        tray.RaiseRestoreDisplays();
        await WaitForAsync(() => recovery.Calls == 1);

        Assert.AreEqual("Display recovery complete", tray.Notifications.Single().Title);
        Assert.AreEqual(0, tray.State!.Profiles.Count);
        Assert.AreEqual(1, window.Refreshes);
    }

    [TestMethod]
    public async Task Restore_all_displays_does_not_apply_or_depend_on_laptop_only_saved_profile()
    {
        var profile = Profile();
        var profiles = new Profiles(profile, Applied());
        var tray = new Tray();
        var recovery = new Recovery();
        using var controller = new BackgroundUtilityController(profiles, new(profiles), tray, new Startup(),
            new HotkeyService(new HotkeyStore(), new Registrar()), new Dispatcher(), new Window(), () => { },
            displayRecovery: recovery);
        await controller.InitializeAsync();

        tray.RaiseRestoreDisplays();
        await WaitForAsync(() => recovery.Calls == 1);

        Assert.AreEqual(0, profiles.ApplyCalls);
        Assert.AreEqual(1, tray.State!.Profiles.Count);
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
    public async Task Paused_background_blocks_tray_and_hotkey_profiles_until_resumed()
    {
        var profile = Profile();
        var profiles = new Profiles(profile, Applied());
        var tray = new Tray();
        var registrar = new Registrar();
        var binding = new ProfileHotkeyBinding(profile.Id, HotkeyModifiers.Control, 0x31);
        var hotkeys = new HotkeyService(new HotkeyStore { Items = [binding] }, registrar);
        using var controller = new BackgroundUtilityController(profiles, new(profiles), tray,
            new Startup(), hotkeys, new Dispatcher(), new Window(), () => { });
        await controller.InitializeAsync();
        var clearsBeforePause = registrar.Clears;

        await controller.SetRunningAsync(false);
        tray.RaiseProfile(profile.Id);
        registrar.Raise(profile.Id);
        await Task.Delay(30);

        Assert.IsFalse(controller.IsRunning);
        Assert.IsFalse(hotkeys.ActionsEnabled);
        Assert.AreEqual(clearsBeforePause + 1, registrar.Clears);
        Assert.AreEqual(0, profiles.ApplyCalls);
        Assert.AreEqual("DisplayCore is paused", tray.Notifications.Single().Title);

        await controller.SetRunningAsync(true);
        tray.RaiseProfile(profile.Id);
        await WaitForAsync(() => profiles.ApplyCalls == 1);

        Assert.IsTrue(controller.IsRunning);
        Assert.IsTrue(hotkeys.ActionsEnabled);
        Assert.AreEqual(clearsBeforePause + 2, registrar.Clears);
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
    public async Task Disabling_windows_startup_also_clears_start_minimized()
    {
        var profile = Profile();
        var profiles = new Profiles(profile, Applied());
        var startup = new Startup { Enabled = true, StartMinimized = true };
        var preference = new StartMinimizedPreferenceFixture { Enabled = true };
        using var controller = new BackgroundUtilityController(profiles, new(profiles), new Tray(), startup,
            new HotkeyService(new HotkeyStore(), new Registrar()), new Dispatcher(), new Window(), () => { },
            startMinimizedPreference: preference);
        await controller.InitializeAsync();

        var result = await controller.SetStartupEnabledAsync(false);

        Assert.IsTrue(result.Succeeded);
        Assert.IsFalse(controller.StartupEnabled);
        Assert.IsFalse(controller.StartMinimized);
        Assert.IsFalse(preference.Enabled);
        Assert.IsFalse(startup.Enabled);
        Assert.IsFalse(startup.StartMinimized);
    }

    [TestMethod]
    public async Task Initialization_clears_stale_minimized_preference_when_startup_is_disabled()
    {
        var profile = Profile();
        var profiles = new Profiles(profile, Applied());
        var preference = new StartMinimizedPreferenceFixture { Enabled = true };
        using var controller = new BackgroundUtilityController(profiles, new(profiles), new Tray(), new Startup(),
            new HotkeyService(new HotkeyStore(), new Registrar()), new Dispatcher(), new Window(), () => { },
            startMinimizedPreference: preference);

        await controller.InitializeAsync();

        Assert.IsFalse(controller.StartupEnabled);
        Assert.IsFalse(controller.StartMinimized);
        Assert.IsFalse(preference.Enabled);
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

    [TestMethod]
    public async Task Start_minimized_setting_persists_and_updates_active_startup_command()
    {
        var profile = Profile();
        var profiles = new Profiles(profile, Applied());
        var startup = new Startup { Enabled = true, StartMinimized = true };
        var preference = new StartMinimizedPreferenceFixture { Enabled = true };
        using var controller = new BackgroundUtilityController(profiles, new(profiles), new Tray(), startup,
            new HotkeyService(new HotkeyStore(), new Registrar()), new Dispatcher(), new Window(), () => { },
            startMinimizedPreference: preference);
        await controller.InitializeAsync();

        var result = await controller.SetStartMinimizedAsync(false);

        Assert.IsTrue(result.Succeeded);
        Assert.IsFalse(controller.StartMinimized);
        Assert.IsFalse(preference.Enabled);
        Assert.IsFalse(startup.StartMinimized);
        Assert.AreEqual(1, startup.Writes);
    }

    [TestMethod]
    public async Task Start_minimized_cannot_be_enabled_without_windows_startup()
    {
        var profile = Profile();
        var profiles = new Profiles(profile, Applied());
        var startup = new Startup { Enabled = false, StartMinimized = false };
        var preference = new StartMinimizedPreferenceFixture { Enabled = false };
        using var controller = new BackgroundUtilityController(profiles, new(profiles), new Tray(), startup,
            new HotkeyService(new HotkeyStore(), new Registrar()), new Dispatcher(), new Window(), () => { },
            startMinimizedPreference: preference);
        await controller.InitializeAsync();

        var result = await controller.SetStartMinimizedAsync(true);

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(result.Enabled);
        Assert.AreEqual("Enable Start with Windows first.", result.Error);
        Assert.IsFalse(controller.StartMinimized);
        Assert.IsFalse(preference.Enabled);
        Assert.IsFalse(controller.StartupEnabled);
        Assert.IsFalse(startup.Enabled);
        Assert.AreEqual(0, startup.Writes);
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

    private sealed class EmptyProfiles : IDisplayProfileService
    {
        public Task<IReadOnlyList<DisplayProfile>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DisplayProfile>>([]);
        public Task<DisplayProfile> CaptureAsync(string name, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<ProfileApplyResult> ApplyAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class Recovery : IDisplayRecoveryService
    {
        public int Calls;
        public Task<IReadOnlyList<ConnectedInactiveDisplay>> GetConnectedInactiveDisplaysAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConnectedInactiveDisplay>>([]);
        public Task<DisplayRecoveryResult> RestoreAllDisplaysAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new DisplayRecoveryResult(true, true, "Restored."));
        }
    }

    private sealed class Tray : ITrayIcon
    {
        public event EventHandler? OpenRequested { add { } remove { } }
        public event EventHandler? ExitRequested { add { } remove { } }
        public event EventHandler? StartupToggleRequested { add { } remove { } }
        public event EventHandler? RestoreDisplaysRequested;
        public event EventHandler<TrayProfileEventArgs>? ProfileRequested;
        public TrayState? State;
        public List<(string Title, string Message, UserNotificationSeverity Severity)> Notifications { get; } = [];
        public void Update(TrayState state) => State = state;
        public void ShowNotification(string title, string message, UserNotificationSeverity severity) =>
            Notifications.Add((title, message, severity));
        public void RaiseProfile(Guid id) => ProfileRequested?.Invoke(this, new(id));
        public void RaiseRestoreDisplays() => RestoreDisplaysRequested?.Invoke(this, EventArgs.Empty);
        public void Dispose() { }
    }

    private sealed class Registrar : IGlobalHotkeyRegistrar
    {
        public event EventHandler<ProfileHotkeyEventArgs>? Pressed;
        public int Clears;
        public HotkeyRegistrationResult Register(ProfileHotkeyBinding binding) => new(true);
        public void Clear() => Clears++;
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
        public bool StartMinimized = true;
        public bool ThrowOnSet;
        public int Writes;
        public bool IsEnabled(bool startMinimized) => Enabled && StartMinimized == startMinimized;
        public void SetEnabled(bool enabled, bool startMinimized)
        {
            if (ThrowOnSet) throw new InvalidOperationException("fixture");
            Enabled = enabled;
            StartMinimized = startMinimized;
            Writes++;
        }
    }

    private sealed class StartMinimizedPreferenceFixture : IStartMinimizedPreference
    {
        public bool Enabled { get; set; } = true;
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
        { Enabled = enabled; return Task.CompletedTask; }
    }

    private sealed class Dispatcher : IUiDispatcher
    {
        public bool TryEnqueue(Action action) { action(); return true; }
    }

    private sealed class Window : IBackgroundWindow
    {
        public int Opens, WallpaperOpens, Refreshes;
        public void ShowAndActivate() => Opens++;
        public void OpenWallpapers() => WallpaperOpens++;
        public void RefreshDisplays() => Refreshes++;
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
