using System.Text.Json;
using Microsoft.UI.Xaml;
using DisplayCore.Application.Displays;
using DisplayCore.Platform.Windows.Displays;
using DisplayCore.Platform.Windows.Persistence;
using DisplayCore.Platform.Windows.Wallpapers;
using DisplayCore.Application.Wallpapers;

namespace DisplayCore.App;

public partial class App : Microsoft.UI.Xaml.Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var window = new MainWindow();
        _window = window;
        IDisplayChangeSource changes;
        string? notificationWarning = null;
        try
        {
            changes = new WindowsDisplayChangeSource(WinRT.Interop.WindowNative.GetWindowHandle(window));
        }
        catch (DisplayDiscoveryException exception)
        {
            changes = new NoDisplayChanges();
            notificationWarning = exception.Message + " Use Refresh to update displays manually.";
        }
        var provider = new IdentityDisplayProvider(new WindowsDisplayProvider(),
            new JsonDisplayRegistryStore(JsonDisplayRegistryStore.DefaultPath));
        var decisionSink = CreateDecisionSink();
        var wallpaperProvider = new WallpaperReconciliationService(provider, new WindowsWallpaperProvider(),
            new JsonWallpaperStore(JsonWallpaperStore.DefaultPath), decisions: decisionSink);
        window.StartDiscovery(new DisplayDiscoveryService(wallpaperProvider, new WallpaperRefreshSource(changes, decisionSink)), notificationWarning);
        _window.Activate();
    }

    private sealed class NoDisplayChanges : IDisplayChangeSource
    {
        public event EventHandler? Changed { add { } remove { } }
        public void Dispose() { }
    }

    private static IWallpaperDecisionSink? CreateDecisionSink()
    {
        var path = Environment.GetEnvironmentVariable("DISPLAYCORE_WALLPAPER_TRACE");
        return string.IsNullOrWhiteSpace(path) ? null : new JsonLineDecisionSink(Path.GetFullPath(path));
    }

    private sealed class JsonLineDecisionSink : IWallpaperDecisionSink
    {
        private readonly string _path;
        private readonly object _gate = new();
        public JsonLineDecisionSink(string path)
        {
            _path = path;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        }
        public void Write(WallpaperDecision decision)
        {
            lock (_gate) File.AppendAllText(_path, JsonSerializer.Serialize(decision) + Environment.NewLine);
        }
    }
}
