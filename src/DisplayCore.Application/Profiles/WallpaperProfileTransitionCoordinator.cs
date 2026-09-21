using DisplayCore.Application.Wallpapers;

namespace DisplayCore.Application.Profiles;

public sealed class WallpaperProfileTransitionCoordinator(
    WallpaperReconciliationService reconciliation, WallpaperRefreshSource refresh) : IProfileTransitionCoordinator
{
    public void BeginProfileTransition()
    {
        reconciliation.BeginProfileTransition();
        refresh.RestartConvergence("ProfileTransition", protectionRequested: false);
    }

    public void BeginPostApplyConvergence() =>
        refresh.RestartConvergence("ProfilePostApply", protectionRequested: false);
}
