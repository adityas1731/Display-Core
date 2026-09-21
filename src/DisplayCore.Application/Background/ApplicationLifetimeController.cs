using DisplayCore.Application.Diagnostics;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Application.Background;

public interface IBackgroundWindow
{
    void OpenWallpapers() => ShowAndActivate();
    void RefreshDisplays() { }
    void ShowAndActivate();
    void Hide();
    void CloseForExit();
}

public sealed class ApplicationLifetimeController(IBackgroundWindow window, Action cleanup, Action terminate,
    ILogger<ApplicationLifetimeController>? logger = null)
{
    private readonly ILogger<ApplicationLifetimeController> _logger = FailureIsolatedLogger.Wrap(logger);
    private int _exiting;

    public bool IsExiting => Volatile.Read(ref _exiting) != 0;

    public void Start(bool background)
    {
        _logger.LogInformation("DisplayCore launch mode: {LaunchMode}.", background ? "background" : "foreground");
        if (background) window.Hide();
        else window.ShowAndActivate();
    }

    public bool HandleCloseRequested()
    {
        if (IsExiting) return false;
        window.Hide();
        _logger.LogDebug("Main window hidden; DisplayCore remains active in the notification area.");
        return true;
    }

    public void HandleSecondActivation(bool background)
    {
        if (!background && !IsExiting) window.ShowAndActivate();
    }

    public void Exit()
    {
        if (Interlocked.Exchange(ref _exiting, 1) != 0) return;
        _logger.LogInformation("Explicit DisplayCore exit requested.");
        try { cleanup(); }
        finally
        {
            try { window.CloseForExit(); }
            finally { terminate(); }
        }
    }
}
