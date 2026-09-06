using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;

namespace DisplayCore.Application.Profiles;

public enum ProfileApplyStatus
{
    Applied,
    FailedBeforeMutation,
    RolledBack,
    RollbackFailed,
    PartiallyApplied,
    Unavailable,
    Ambiguous
}

public sealed record ProfileApplyResult(
    ProfileApplyStatus Status,
    IReadOnlyList<string> Diagnostics,
    bool NativeMutationAttempted = false,
    bool RollbackAttempted = false,
    bool RollbackSucceeded = false,
    bool FinalTopologyVerified = false)
{
    public bool Succeeded => Status == ProfileApplyStatus.Applied && FinalTopologyVerified;
}

/// <summary>Application-owned, diagnostic-only context for one profile-apply request.</summary>
public sealed record DisplayProfileApplyContext(string TransactionId);

public interface IDisplayProfileStore
{
    Task<IDisplayProfileStoreSession> OpenAsync(CancellationToken cancellationToken = default);
}

public interface IDisplayProfileStoreSession : IAsyncDisposable
{
    IReadOnlyList<DisplayProfile> Profiles { get; }
    Task SaveAsync(IReadOnlyList<DisplayProfile> profiles, CancellationToken cancellationToken = default);
}

public interface IDisplayProfileApplier
{
    Task<ProfileApplyResult> ApplyAsync(DisplayProfile profile, IReadOnlyList<KnownDisplay> knownDisplays,
        DisplayProfileApplyContext context,
        CancellationToken cancellationToken = default);
}

public interface IDisplayProfileService
{
    Task<IReadOnlyList<DisplayProfile>> ListAsync(CancellationToken cancellationToken = default);
    Task<DisplayProfile> CaptureAsync(string name, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    Task<ProfileApplyResult> ApplyAsync(Guid id, CancellationToken cancellationToken = default);
}

public interface IProfileTransitionCoordinator
{
    void BeginProfileTransition();
    void BeginPostApplyConvergence();
}

public sealed class DisplayProfileException(string message, Exception? innerException = null) : Exception(message, innerException);
