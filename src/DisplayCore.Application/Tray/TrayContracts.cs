namespace DisplayCore.Application.Tray;

public enum UserNotificationSeverity { Information, Warning, Error }

public sealed record TrayProfile(Guid Id, string Name);
public sealed record TrayState(IReadOnlyList<TrayProfile> Profiles, bool StartWithWindows,
    Guid? LastAppliedProfileId = null, bool ProfileApplyBusy = false);

public sealed class TrayProfileEventArgs(Guid profileId) : EventArgs
{
    public Guid ProfileId { get; } = profileId;
}

public interface ITrayIcon : IDisposable
{
    event EventHandler? OpenRequested;
    event EventHandler? ExitRequested;
    event EventHandler? StartupToggleRequested;
    event EventHandler? RestoreDisplaysRequested;
    event EventHandler<TrayProfileEventArgs>? ProfileRequested;
    void Update(TrayState state);
    void ShowNotification(string title, string message, UserNotificationSeverity severity);
}
