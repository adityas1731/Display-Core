using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Dispatching;
using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using DisplayCore.Application.Background;
using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Appearance;
using DisplayCore.Application.Presentation;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Hotkeys;
using DisplayCore.Platform.Windows.Displays;
using DisplayCore.Platform.Windows.Hotkeys;
using DisplayCore.Platform.Windows.Persistence;
using DisplayCore.Platform.Windows.Wallpapers;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Application.Profiles;
using DisplayCore.Application.Startup;
using DisplayCore.Application.Tray;
using DisplayCore.Platform.Windows.Profiles;
using DisplayCore.Platform.Windows.Diagnostics;
using DisplayCore.Platform.Windows.Startup;
using DisplayCore.Platform.Windows.Tray;
using DisplayCore.Remote;
using DisplayCore.Platform.Windows.Remote;

namespace DisplayCore.App;

public partial class App : Microsoft.UI.Xaml.Application
{
    private Window? _window;
    private DisplayCoreLogging? _logging;
    private AppInstance? _instance;
    private DispatcherQueue? _dispatcher;
    private BackgroundUtilityController? _background;
    private ApplicationLifetimeController? _lifetime;
    private ILogger<App>? _logger;
    private RemoteControlController? _remote;

    public App()
    {
        InitializeComponent();
    }

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        var launchedForWindowsStartup = StartupLaunchDecision.IsWindowsStartup(
            args.Arguments, Environment.GetCommandLineArgs());
        var current = AppInstance.GetCurrent();
        var registered = AppInstance.FindOrRegisterForKey("DisplayCore.Main");
        if (!registered.IsCurrent)
        {
            await registered.RedirectActivationToAsync(current.GetActivatedEventArgs());
            Exit();
            return;
        }
        _instance = registered;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _instance.Activated += OnActivated;

        var diagnosticPreference = new DiagnosticLoggingPreference(
            new JsonDiagnosticLoggingPreferenceStore(JsonDiagnosticLoggingPreferenceStore.DefaultPath));
        string? diagnosticPreferenceError = null;
        try { await diagnosticPreference.LoadAsync(); }
        catch (DiagnosticLoggingSettingsException exception) { diagnosticPreferenceError = exception.Message; }

        _logging = DisplayCoreLogging.Create(diagnosticPreference.Enabled);
        var diagnosticSettings = new DiagnosticLoggingSettings(
            diagnosticPreference, _logging, diagnosticPreferenceError);
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        var loggerFactory = _logging.Factory;
        _logger = loggerFactory.CreateLogger<App>();
        _logger.LogInformation(
            "DIAGNOSTIC SESSION START. DisplayCore={Version}; configuration={Configuration}; OS={OperatingSystem}; processArchitecture={ProcessArchitecture}; appArchitecture={RuntimeIdentifier}. This compact log can be pasted into support or an AI assistant for troubleshooting.",
            Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown", BuildConfiguration,
            Environment.OSVersion.VersionString, RuntimeInformation.ProcessArchitecture,
            RuntimeInformation.RuntimeIdentifier);
        if (_logging.InitializationError is { } loggingError)
            _logger.LogWarning("Persistent logging is unavailable; DisplayCore will continue without file logs: {LoggingError}",
                loggingError);

        var appearance = new AppearanceSettings(
            new JsonAppearancePreferenceStore(JsonAppearancePreferenceStore.DefaultPath));
        try { await appearance.LoadAsync(); }
        catch (AppearanceSettingsException exception)
        {
            _logger.LogWarning(exception, "Appearance preference could not be loaded; using System appearance.");
        }

        var window = new MainWindow();
        window.ConfigureLogging(loggerFactory.CreateLogger<MainWindow>());
        var aliases = new DisplayAliases(new JsonDisplayAliasStore(JsonDisplayAliasStore.DefaultPath));
        try { await aliases.LoadAsync(); }
        catch (DisplayAliasException exception) { _logger.LogWarning(exception, "Display names could not be loaded."); }
        _window = window;
        window.ConfigureAppearance(appearance);
        IDisplayChangeSource changes;
        string? notificationWarning = null;
        try
        {
            changes = new WindowsDisplayChangeSource(WinRT.Interop.WindowNative.GetWindowHandle(window),
                loggerFactory.CreateLogger<WindowsDisplayChangeSource>());
        }
        catch (DisplayDiscoveryException exception)
        {
            changes = new NoDisplayChanges();
            notificationWarning = exception.Message + " Use Refresh to update displays manually.";
        }
        var provider = new IdentityDisplayProvider(
            new WindowsDisplayProvider(loggerFactory.CreateLogger<WindowsDisplayProvider>()),
            new JsonDisplayRegistryStore(JsonDisplayRegistryStore.DefaultPath),
            loggerFactory.CreateLogger<IdentityDisplayProvider>());
        var nativeWallpapers = new WindowsWallpaperProvider(
            loggerFactory.CreateLogger<WindowsWallpaperProvider>());
        var wallpaperAssignments = new JsonWallpaperStore(JsonWallpaperStore.DefaultPath);
        var wallpaperProvider = new WallpaperReconciliationService(provider, nativeWallpapers,
            wallpaperAssignments,
            logger: loggerFactory.CreateLogger<WallpaperReconciliationService>());
        IDisplayChangeSource? wallpaperSettingChanges = null;
        try
        {
            wallpaperSettingChanges = new WindowsWallpaperSettingChangeSource(
                loggerFactory.CreateLogger<WindowsWallpaperSettingChangeSource>());
        }
        catch (DisplayDiscoveryException exception)
        {
            _logger.LogWarning(exception,
                "Wallpaper setting notifications are unavailable; manual Refresh remains available.");
        }
        var refreshSource = wallpaperSettingChanges is null
            ? new WallpaperRefreshSource(changes,
                logger: loggerFactory.CreateLogger<WallpaperRefreshSource>())
            : new WallpaperRefreshSource(changes, wallpaperSettingChanges,
                logger: loggerFactory.CreateLogger<WallpaperRefreshSource>());
        refreshSource.ConnectionTransitionStarted += (_, _) => wallpaperProvider.BeginConnectionTransition();
        refreshSource.FinalAttemptStarting += (_, _) => wallpaperProvider.ExposeTransientWarnings();
        var wallpaperImages = new WindowsWallpaperImageCatalog();
        var wallpaperLibrary = new WallpaperLibraryService(
            new JsonWallpaperLibraryStore(JsonWallpaperLibraryStore.DefaultPath), wallpaperImages);
        var wallpaperApply = new WallpaperApplyService(provider, nativeWallpapers, wallpaperAssignments,
            wallpaperImages, refreshSource);
        window.ConfigureWallpapers(wallpaperLibrary, wallpaperApply);
        var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        IGlobalHotkeyRegistrar registrar;
        try
        {
            registrar = new WindowsGlobalHotkeyRegistrar(windowHandle,
                loggerFactory.CreateLogger<WindowsGlobalHotkeyRegistrar>());
        }
        catch (Exception exception)
        {
            registrar = new NoHotkeys();
            _logger.LogError(exception, "Global hotkey initialization failed.");
        }
        var hotkeys = new HotkeyService(new JsonHotkeyStore(JsonHotkeyStore.DefaultPath), registrar,
            loggerFactory.CreateLogger<HotkeyService>());
        var profileApplier = new WindowsDisplayProfileApplier(
            loggerFactory.CreateLogger<WindowsDisplayProfileApplier>());
        var transitions = new WallpaperProfileTransitionCoordinator(wallpaperProvider, refreshSource);
        var profiles = new DisplayProfileService(wallpaperProvider,
            new JsonDisplayProfileStore(JsonDisplayProfileStore.DefaultPath),
            profileApplier,
            transitions,
            logger: loggerFactory.CreateLogger<DisplayProfileService>(), hotkeyDependencies: hotkeys);
        var mutations = new DisplayMutationCoordinator();
        window.ConfigureMutationCoordinator(mutations);
        var commands = new ProfileCommandService(profiles, loggerFactory.CreateLogger<ProfileCommandService>(), mutations);
        var displayRecovery = new WindowsDisplayRecoveryService(provider, refreshSource,
            loggerFactory.CreateLogger<WindowsDisplayRecoveryService>());
        window.ConfigureDisplayRecovery(displayRecovery);
        var displayLayout = new DisplayLayoutService(wallpaperProvider, profileApplier, transitions,
            loggerFactory.CreateLogger<DisplayLayoutService>());
        window.ConfigureDisplayLayout(displayLayout);
        var displayModes = new WindowsDisplayModeCatalog(wallpaperProvider);
        var displayAdvanced = new WindowsDisplayAdvancedInfoProvider(wallpaperProvider);
        var displayScale = new WindowsScaleService(wallpaperProvider,
            loggerFactory.CreateLogger<WindowsScaleService>());
        var advancedColor = new WindowsAdvancedColorService(wallpaperProvider,
            loggerFactory.CreateLogger<WindowsAdvancedColorService>());
        var colorProfiles = new WindowsColorProfileService(wallpaperProvider,
            loggerFactory.CreateLogger<WindowsColorProfileService>());
        var brightness = new WindowsDisplayBrightnessService(wallpaperProvider,
            loggerFactory.CreateLogger<WindowsDisplayBrightnessService>());
        window.ConfigureDisplaySettings(
            new DisplaySettingsService(wallpaperProvider, displayModes, displayAdvanced,
                displayScale, advancedColor, colorProfiles, brightness),
            new DisplaySettingsTransactionService(displayModes, displayLayout, displayScale,
                loggerFactory.CreateLogger<DisplaySettingsTransactionService>()), brightness);
        var profileOrder = new ProfileOrderPreferences(new JsonProfileOrderStore(JsonProfileOrderStore.DefaultPath));
        try { await profileOrder.LoadAsync(); }
        catch (ProfileOrderException exception)
        { _logger.LogWarning(exception, "Saved profile order is unavailable; using the default order."); }
        window.ConfigureProfileOrder(profileOrder);
        window.StartDiscovery(new DisplayDiscoveryService(wallpaperProvider, refreshSource,
            loggerFactory.CreateLogger<DisplayDiscoveryService>()), profiles, commands, notificationWarning);

        ITrayIcon tray;
        var trayAvailable = true;
        try
        {
            tray = new WindowsTrayIcon(windowHandle, DisplayCoreIconAssets.IconPath,
                loggerFactory.CreateLogger<WindowsTrayIcon>());
        }
        catch (Exception exception)
        {
            trayAvailable = false;
            tray = new NoTrayIcon();
            _logger.LogError(exception, "Notification-area initialization failed.");
        }
        var startup = new WindowsStartupRegistration(loggerFactory.CreateLogger<WindowsStartupRegistration>());
        var startMinimizedPreference = new StartMinimizedPreference(
            new JsonStartMinimizedPreferenceStore(JsonStartMinimizedPreferenceStore.DefaultPath));
        var dispatcher = new WinUiDispatcher(_dispatcher);

        _lifetime = new(window, ShutdownServices, Exit,
            loggerFactory.CreateLogger<ApplicationLifetimeController>());
        window.ConfigureCloseRequest(() => trayAvailable
            ? _lifetime.HandleCloseRequested()
            : false);
        window.ReallyClosed += (_, _) => { if (_lifetime is { IsExiting: false }) _lifetime.Exit(); };
        _background = new(profiles, commands, tray, startup, hotkeys, dispatcher, window,
            _lifetime.Exit, loggerFactory.CreateLogger<BackgroundUtilityController>(), startMinimizedPreference,
            displayRecovery, mutations);
        window.ProfilesChanged += (_, _) => _ = _background.ProfilesChangedAsync();
        try { await _background.InitializeAsync(); }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Background utility initialization failed.");
            trayAvailable = false;
        }
        window.ConfigureBackground(_background);
        window.ConfigureInterface(aliases, hotkeys, wallpaperImages, diagnosticSettings);
        var authority = new RemoteAuthority(new JsonRemoteControlStore(JsonRemoteControlStore.DefaultPath),
            logger: loggerFactory.CreateLogger<RemoteAuthority>());
        var remoteProfiles = new RemoteProfileFacade(profiles, commands, wallpaperProvider,
            () => dispatcher.TryEnqueue(window.RefreshDisplays), () => _background?.IsRunning == true);
        _remote = new(authority, new RemoteServer(authority, remoteProfiles, loggerFactory.CreateLogger<RemoteServer>(),
                accentColor: WindowsRemoteAppearance.GetAccentColor),
            new WindowsRemoteNetworkCatalog(loggerFactory.CreateLogger<WindowsRemoteNetworkCatalog>()),
            loggerFactory.CreateLogger<RemoteControlController>(), new WindowsRemoteDiscovery());
        window.ConfigureRemoteControl(_remote);
        await _remote.InitializeAsync();
        _lifetime.Start(StartupLaunchDecision.ShouldStartInBackground(
            launchedForWindowsStartup, _background.StartMinimized, trayAvailable));
    }

    private static string BuildConfiguration
    {
        get
        {
#if DEBUG
            return "Debug";
#else
            return "Release";
#endif
        }
    }

    private void OnProcessExit(object? sender, EventArgs args)
    {
        _logging?.Dispose();
        _logging = null;
    }

    private void OnActivated(object? sender, AppActivationArguments args)
    {
        var launchedForWindowsStartup = args.Data is ILaunchActivatedEventArgs launch &&
            StartupLaunchDecision.IsWindowsStartup(launch.Arguments);
        var background = StartupLaunchDecision.ShouldStartInBackground(
            launchedForWindowsStartup, _background?.StartMinimized ?? true, trayAvailable: true);
        _dispatcher?.TryEnqueue(() => _lifetime?.HandleSecondActivation(background));
    }

    private void ShutdownServices()
    {
        _logger?.LogInformation("DisplayCore background services are shutting down.");
        try
        {
            // Shutdown is synchronous in the existing lifetime controller. Drain Kestrel off the UI context.
            if (_remote is { } remote) Task.Run(async () => await remote.DisposeAsync()).GetAwaiter().GetResult();
        }
        catch (Exception exception) { _logger?.LogError(exception, "Remote service cleanup failed during exit."); }
        _remote = null;
        try { _background?.Dispose(); }
        catch (Exception exception) { _logger?.LogError(exception, "Background service cleanup failed during exit."); }
        finally
        {
            _background = null;
            if (_instance is not null) _instance.Activated -= OnActivated;
            _instance = null;
            _logging?.Dispose();
            _logging = null;
        }
    }

    private sealed class NoDisplayChanges : IDisplayChangeSource
    {
        public event EventHandler? Changed { add { } remove { } }
        public void Dispose() { }
    }

    private sealed class NoHotkeys : IGlobalHotkeyRegistrar
    {
        public event EventHandler<ProfileHotkeyEventArgs>? Pressed { add { } remove { } }
        public HotkeyRegistrationResult Register(ProfileHotkeyBinding binding) =>
            new(false, "Global hotkey support could not be initialized.");
        public void Unregister(ProfileHotkeyBinding binding) { }
        public void Clear() { }
        public void Dispose() { }
    }

    private sealed class NoTrayIcon : ITrayIcon
    {
        public event EventHandler? OpenRequested { add { } remove { } }
        public event EventHandler? ExitRequested { add { } remove { } }
        public event EventHandler? StartupToggleRequested { add { } remove { } }
        public event EventHandler? RestoreDisplaysRequested { add { } remove { } }
        public event EventHandler<TrayProfileEventArgs>? ProfileRequested { add { } remove { } }
        public void Update(TrayState state) { }
        public void ShowNotification(string title, string message, UserNotificationSeverity severity) { }
        public void Dispose() { }
    }

    private sealed class WinUiDispatcher(DispatcherQueue dispatcher) : IUiDispatcher
    {
        public bool TryEnqueue(Action action) => dispatcher.TryEnqueue(() => action());
    }

}
