using DisplayCore.Application.Wallpapers;

namespace DisplayCore.Application.Profiles;

public sealed class WallpaperProfileTransitionCoordinator(
    WallpaperReconciliationService reconciliation, WallpaperRefreshSource refresh) : IProfileTransitionCoordinator
{
    public void BeginProfileTransition()
    {
        reconciliation.BeginProfileTransition();
        refresh.RestartConvergence();
    }

    public void BeginPostApplyConvergence() => refresh.RestartConvergence();
}
