using DisplayCore.Application.Displays;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Profiles;

namespace DisplayCore.Remote;

public sealed record RemoteProfile(Guid Id, string Name, int DisplayCount, bool Current);
public sealed record RemoteState(Guid? CurrentProfileId, string CurrentProfile, IReadOnlyList<RemoteProfile> Profiles)
{
    public string? AccentColor { get; init; }
    public Guid ServerId { get; init; }
}
public sealed class RemoteStateBusyException : Exception;
public sealed record RemoteApplyResult(string Status, bool Succeeded = false, bool NativeMutationAttempted = false,
    bool RollbackAttempted = false, bool RollbackSucceeded = false, bool FinalTopologyVerified = false);

public interface IRemoteProfileFacade
{
    Task<RemoteState> ReadAsync(CancellationToken cancellationToken);
    Task<RemoteApplyResult> ApplyAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>Only lists and applies saved profiles; never delegates arbitrary service names or commands.</summary>
public sealed class RemoteProfileFacade(IDisplayProfileService profiles, ProfileCommandService commands,
    IDisplayProvider displays, Action? applied = null, Func<bool>? isRunning = null) : IRemoteProfileFacade
{
    private readonly object _readSync = new();
    private Task<RemoteState>? _read;
    private long _readRevision;

    public async Task<RemoteState> ReadAsync(CancellationToken cancellationToken)
    {
        // State discovery shares native/identity/store gates with profile preflight. Never queue
        // every browser behind that work or report an intermediate Windows topology as current.
        var revision = commands.StateRevision;
        if (commands.IsBusy) throw new RemoteStateBusyException();
        Task<RemoteState> read;
        long readRevision;
        lock (_readSync)
        {
            if (_read is null)
            {
                _readRevision = revision;
                _read = Task.Run(async () =>
                {
                    using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    return await ReadStateAsync(budget.Token);
                });
                // A client may leave or time out while discovery finishes; observe any later fault.
                _ = _read.ContinueWith(t => _ = t.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            read = _read;
            readRevision = _readRevision;
        }
        try
        {
            var state = await read.WaitAsync(TimeSpan.FromSeconds(1), cancellationToken);
            if (commands.IsBusy || revision != commands.StateRevision || readRevision != revision)
                throw new RemoteStateBusyException();
            return state;
        }
        catch (TimeoutException) { throw new RemoteStateBusyException(); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new RemoteStateBusyException(); }
        finally
        {
            // Keep unfinished discovery for the next caller instead of starting another queued read.
            // Once consumed (or failed), the next poll discovers afresh; this is not a state cache.
            lock (_readSync) if (ReferenceEquals(_read, read) && read.IsCompleted) _read = null;
        }
    }

    private async Task<RemoteState> ReadStateAsync(CancellationToken cancellationToken)
    {
        var revision = commands.StateRevision;
        if (commands.IsBusy) throw new RemoteStateBusyException();
        var saved = await profiles.ListAsync(cancellationToken);
        if (commands.IsBusy) throw new RemoteStateBusyException();
        var snapshot = await displays.GetDisplaysAsync(cancellationToken);
        if (commands.IsBusy || revision != commands.StateRevision) throw new RemoteStateBusyException();
        var active = snapshot.Displays.Where(e => e.Display.IsActive).ToArray();
        var trusted = active.All(e => e.Identity is { Id: not null,
            Confidence: DisplayCore.Core.Displays.IdentityConfidence.Strong or DisplayCore.Core.Displays.IdentityConfidence.Exact,
            Result: DisplayCore.Core.Displays.IdentityResult.New or DisplayCore.Core.Displays.IdentityResult.Matched });
        var targets = trusted ? active.Select(e => new DisplayProfileTarget(e.Identity!.Id!.Value, true,
            e.Display.IsPrimary, e.Display.Position, e.Display.Resolution, e.Display.RefreshRate, e.Display.Orientation)).ToArray() : [];
        // Exact rational refresh rates and canonical topology; never trust "last applied" or device name.
        var topology = trusted ? DisplayProfileTopology.Create(targets) : null;
        var matching = topology is null ? [] : saved.Where(p => topology.IsEquivalentTo(DisplayProfileTopology.Create(p.Displays))).ToArray();
        var current = matching.Length == 1 ? matching[0] : null;
        return new(current?.Id, current?.Name ?? "Custom", saved.Select(p => new RemoteProfile(p.Id, p.Name,
            p.Displays.Count(d => d.Enabled), p.Id == current?.Id)).ToArray());
    }

    public async Task<RemoteApplyResult> ApplyAsync(Guid id, CancellationToken cancellationToken)
    {
        if (isRunning?.Invoke() == false || commands.IsBusy) return new("busy");
        var profile = (await profiles.ListAsync(cancellationToken)).SingleOrDefault(p => p.Id == id);
        if (profile is null) return new("not_found");
        var outcome = await commands.ApplyAsync(id, profile.Name, ProfileCommandSource.Remote, cancellationToken);
        if (!outcome.Accepted) return new("busy");
        if (outcome.Result is not { } result) return new("apply_failed");
        if (result.Status == ProfileApplyStatus.Unavailable
            && !(await profiles.ListAsync(cancellationToken)).Any(p => p.Id == id)) return new("not_found");
        if (result.Succeeded) applied?.Invoke();
        return From(result);
    }

    public static RemoteApplyResult From(ProfileApplyResult result) => new(result.Succeeded ? "success" : result.Status switch
    {
        ProfileApplyStatus.FailedBeforeMutation => "validation_rejected",
        ProfileApplyStatus.Unavailable or ProfileApplyStatus.Ambiguous => "validation_rejected",
        ProfileApplyStatus.RolledBack => "rollback_succeeded",
        ProfileApplyStatus.RollbackFailed => "rollback_failed",
        ProfileApplyStatus.PartiallyApplied or ProfileApplyStatus.Applied => "verification_failed",
        _ => "apply_failed"
    }, result.Succeeded, result.NativeMutationAttempted, result.RollbackAttempted,
        result.RollbackSucceeded, result.FinalTopologyVerified);
}
