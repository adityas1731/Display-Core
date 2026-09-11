using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Dispatching;
using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using DisplayCore.Application.Background;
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

    public App()
    {
        InitializeComponent();
    }

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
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

        _logging = DisplayCoreLogging.Create();
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        var loggerFactory = _logging.Factory;
        _logger = loggerFactory.CreateLogger<App>();
        _logger.LogInformation(
            "DisplayCore {Version} starting; configuration={Configuration}; OS={OperatingSystem}; processArchitecture={ProcessArchitecture}; appArchitecture={RuntimeIdentifier}; logDirectory={LogDirectory}.",
            Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown", BuildConfiguration,
            Environment.OSVersion.VersionString, RuntimeInformation.ProcessArchitecture,
            RuntimeInformation.RuntimeIdentifier, _logging.Directory);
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
        var refreshSource = new WallpaperRefreshSource(changes,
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
        var profiles = new DisplayProfileService(wallpaperProvider,
            new JsonDisplayProfileStore(JsonDisplayProfileStore.DefaultPath),
            new WindowsDisplayProfileApplier(loggerFactory.CreateLogger<WindowsDisplayProfileApplier>()),
            new WallpaperProfileTransitionCoordinator(wallpaperProvider, refreshSource),
            logger: loggerFactory.CreateLogger<DisplayProfileService>(), hotkeyDependencies: hotkeys);
        var commands = new ProfileCommandService(profiles, loggerFactory.CreateLogger<ProfileCommandService>());
        window.StartDiscovery(new DisplayDiscoveryService(wallpaperProvider, refreshSource,
            loggerFactory.CreateLogger<DisplayDiscoveryService>()), profiles, commands, notificationWarning);

        ITrayIcon tray;
        var trayAvailable = true;
        try { tray = new WindowsTrayIcon(windowHandle, loggerFactory.CreateLogger<WindowsTrayIcon>()); }
        catch (Exception exception)
        {
            trayAvailable = false;
            tray = new NoTrayIcon();
            _logger.LogError(exception, "Notification-area initialization failed.");
        }
        var startup = new WindowsStartupRegistration(loggerFactory.CreateLogger<WindowsStartupRegistration>());
        var dispatcher = new WinUiDispatcher(_dispatcher);

        _lifetime = new(window, ShutdownServices, Exit,
            loggerFactory.CreateLogger<ApplicationLifetimeController>());
        window.ConfigureCloseRequest(() => trayAvailable
            ? _lifetime.HandleCloseRequested()
            : false);
        window.ReallyClosed += (_, _) => { if (_lifetime is { IsExiting: false }) _lifetime.Exit(); };
        _background = new(profiles, commands, tray, startup, hotkeys, dispatcher, window,
            _lifetime.Exit, loggerFactory.CreateLogger<BackgroundUtilityController>());
        window.ProfilesChanged += (_, _) => _ = _background.ProfilesChangedAsync();
        try { await _background.InitializeAsync(); }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Background utility initialization failed.");
            trayAvailable = false;
        }
        window.ConfigureBackground(_background);
        window.ConfigureInterface(aliases, hotkeys, wallpaperImages, _logging.InitializationError is null);
        _lifetime.Start(trayAvailable && IsBackground(args.Arguments));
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
        var background = args.Data is ILaunchActivatedEventArgs launch && IsBackground(launch.Arguments);
        _dispatcher?.TryEnqueue(() => _lifetime?.HandleSecondActivation(background));
    }

    private static bool IsBackground(string? arguments) => arguments?.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Any(argument => string.Equals(argument.Trim('"'), "--background", StringComparison.OrdinalIgnoreCase)) == true;

    private void ShutdownServices()
    {
        _logger?.LogInformation("DisplayCore background services are shutting down.");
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
