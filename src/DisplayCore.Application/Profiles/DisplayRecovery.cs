namespace DisplayCore.Application.Profiles;

public sealed record DisplayRecoveryResult(bool Succeeded, bool Changed, string Message,
    bool NativeMutationAttempted = false, bool RollbackAttempted = false, bool RollbackSucceeded = false);

public interface IDisplayRecoveryService
{
    Task<DisplayRecoveryResult> RestoreAllDisplaysAsync(CancellationToken cancellationToken = default);
}
