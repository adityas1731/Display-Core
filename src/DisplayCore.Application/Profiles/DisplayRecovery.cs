namespace DisplayCore.Application.Profiles;

public sealed record DisplayRecoveryResult(bool Succeeded, bool Changed, string Message,
    bool NativeMutationAttempted = false, bool RollbackAttempted = false, bool RollbackSucceeded = false);

public sealed record ConnectedInactiveDisplay(string TargetKey, string Name, string? MonitorDevicePath);

public interface IDisplayRecoveryService
{
    Task<IReadOnlyList<ConnectedInactiveDisplay>> GetConnectedInactiveDisplaysAsync(
        CancellationToken cancellationToken = default);
    Task<DisplayRecoveryResult> RestoreAllDisplaysAsync(CancellationToken cancellationToken = default);
}
