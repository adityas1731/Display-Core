using Microsoft.UI.Xaml;
using DisplayCore.Application.Displays;
using DisplayCore.Platform.Windows.Displays;
using DisplayCore.Platform.Windows.Persistence;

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
        window.StartDiscovery(new DisplayDiscoveryService(provider, changes), notificationWarning);
        _window.Activate();
    }

    private sealed class NoDisplayChanges : IDisplayChangeSource
    {
        public event EventHandler? Changed { add { } remove { } }
        public void Dispose() { }
    }
}
