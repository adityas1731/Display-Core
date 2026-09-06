using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;

namespace DisplayCore.Application.Profiles;

public enum ProfileApplyStatus { Applied, PartiallyApplied, Failed, Unavailable, Ambiguous }

public sealed record ProfileApplyResult(ProfileApplyStatus Status, IReadOnlyList<string> Diagnostics)
{
    public bool Succeeded => Status == ProfileApplyStatus.Applied;
}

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
        CancellationToken cancellationToken = default);
}

public interface IProfileTransitionCoordinator
{
    void BeginProfileTransition();
    void BeginPostApplyConvergence();
}

public sealed class DisplayProfileException(string message, Exception? innerException = null) : Exception(message, innerException);
