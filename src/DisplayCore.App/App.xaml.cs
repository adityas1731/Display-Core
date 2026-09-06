using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.Extensions.Logging;
using DisplayCore.Application.Displays;
using DisplayCore.Platform.Windows.Displays;
using DisplayCore.Platform.Windows.Persistence;
using DisplayCore.Platform.Windows.Wallpapers;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Application.Profiles;
using DisplayCore.Platform.Windows.Profiles;
using DisplayCore.Platform.Windows.Diagnostics;

namespace DisplayCore.App;

public partial class App : Microsoft.UI.Xaml.Application
{
    private Window? _window;
    private DisplayCoreLogging? _logging;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _logging = DisplayCoreLogging.Create();
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        var loggerFactory = _logging.Factory;
        var logger = loggerFactory.CreateLogger<App>();
        logger.LogInformation(
            "DisplayCore {Version} starting; configuration={Configuration}; OS={OperatingSystem}; processArchitecture={ProcessArchitecture}; appArchitecture={RuntimeIdentifier}; logDirectory={LogDirectory}.",
            Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown", BuildConfiguration,
            Environment.OSVersion.VersionString, RuntimeInformation.ProcessArchitecture,
            RuntimeInformation.RuntimeIdentifier, _logging.Directory);
        if (_logging.InitializationError is { } loggingError)
            logger.LogWarning("Persistent logging is unavailable; DisplayCore will continue without file logs: {LoggingError}",
                loggingError);

        var window = new MainWindow();
        _window = window;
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
        var wallpaperProvider = new WallpaperReconciliationService(provider, new WindowsWallpaperProvider(),
            new JsonWallpaperStore(JsonWallpaperStore.DefaultPath),
            logger: loggerFactory.CreateLogger<WallpaperReconciliationService>());
        var refreshSource = new WallpaperRefreshSource(changes,
            logger: loggerFactory.CreateLogger<WallpaperRefreshSource>());
        var profiles = new DisplayProfileService(wallpaperProvider,
            new JsonDisplayProfileStore(JsonDisplayProfileStore.DefaultPath),
            new WindowsDisplayProfileApplier(loggerFactory.CreateLogger<WindowsDisplayProfileApplier>()),
            new WallpaperProfileTransitionCoordinator(wallpaperProvider, refreshSource),
            logger: loggerFactory.CreateLogger<DisplayProfileService>());
        window.StartDiscovery(new DisplayDiscoveryService(wallpaperProvider, refreshSource,
            loggerFactory.CreateLogger<DisplayDiscoveryService>()), profiles, notificationWarning);
        _window.Activate();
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

    private sealed class NoDisplayChanges : IDisplayChangeSource
    {
        public event EventHandler? Changed { add { } remove { } }
        public void Dispose() { }
    }

}
