using DisplayCore.Application.Displays;
using DisplayCore.Application.Diagnostics;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Application.Profiles;

public sealed class DisplayProfileService(IDisplayProvider displays, IDisplayProfileStore store,
    IDisplayProfileApplier applier, IProfileTransitionCoordinator transitions, TimeProvider? timeProvider = null,
    ILogger<DisplayProfileService>? logger = null) : IDisplayProfileService
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ILogger<DisplayProfileService> _logger = FailureIsolatedLogger.Wrap(logger);

    public async Task<IReadOnlyList<DisplayProfile>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var session = await store.OpenAsync(cancellationToken);
        return session.Profiles.OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<DisplayProfile> CaptureAsync(string name, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Capturing display profile {ProfileName}.", name?.Trim());
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var snapshot = await displays.GetDisplaysAsync(cancellationToken);
            var active = snapshot.Displays.Where(entry => entry.Display.IsActive).ToArray();
            if (active.Length == 0) throw new DisplayProfileException("Cannot capture a profile with no active displays.");
            if (active.Any(entry => entry.Identity is not { Id: not null, Result: IdentityResult.New or IdentityResult.Matched,
                Confidence: IdentityConfidence.Strong or IdentityConfidence.Exact }))
                throw new DisplayProfileException("Every active display must have a unique Strong or Exact identity before capture.");

            await using var session = await store.OpenAsync(cancellationToken);
            var existing = session.Profiles.FirstOrDefault(profile => string.Equals(profile.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));
            var now = _time.GetUtcNow();
            var targets = active.Select(entry => new DisplayProfileTarget(entry.Identity!.Id!.Value, true,
                entry.Display.IsPrimary, entry.Display.Position, entry.Display.Resolution, entry.Display.RefreshRate,
                entry.Display.Orientation)).ToList();

            var available = targets.Select(target => target.DisplayId).ToHashSet();
            foreach (var known in snapshot.KnownDisplays.Where(item => !available.Contains(item.Display.Id)))
            {
                var prior = session.Profiles.OrderByDescending(profile => profile.UpdatedAt)
                    .SelectMany(profile => profile.Displays).FirstOrDefault(target => target.DisplayId == known.Display.Id);
                if (prior is not null) targets.Add(prior with { Enabled = false, Primary = false });
            }

            var profile = new DisplayProfile(existing?.Id ?? Guid.NewGuid(), name?.Trim() ?? "", targets,
                existing?.CreatedAt ?? now, now);
            ThrowIfInvalid(profile);
            var updated = session.Profiles.Where(item => item.Id != profile.Id
                && !string.Equals(item.Name, profile.Name, StringComparison.OrdinalIgnoreCase)).Append(profile).ToArray();
            await session.SaveAsync(updated, cancellationToken);
            _logger.LogInformation("Captured display profile {ProfileName} ({ProfileId}) with {EnabledDisplayCount} enabled displays.",
                profile.Name, profile.Id, profile.Displays.Count(target => target.Enabled));
            return profile;
        }
        finally { _gate.Release(); }
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var session = await store.OpenAsync(cancellationToken);
            if (session.Profiles.All(profile => profile.Id != id)) throw new DisplayProfileException("Profile was not found.");
            await session.SaveAsync(session.Profiles.Where(profile => profile.Id != id).ToArray(), cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task<ProfileApplyResult> ApplyAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var context = new DisplayProfileApplyContext(Guid.NewGuid().ToString("N")[..8]);
        ProfileApplyResult? finalResult = null;
        _logger.LogInformation("PROFILE txn={TransactionId} profileId={ProfileId} requested at Application boundary.",
            context.TransactionId, id);
        try
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                DisplayProfile profile;
                KnownDisplay[] known;
                try
                {
                    _logger.LogDebug("PROFILE txn={TransactionId} profile lookup starting.", context.TransactionId);
                    await using var session = await store.OpenAsync(cancellationToken);
                    var storedProfile = session.Profiles.SingleOrDefault(item => item.Id == id);
                    if (storedProfile is null)
                        return finalResult = BeforeMutation(ProfileApplyStatus.Unavailable,
                            "Profile was not found.", []);
                    profile = storedProfile;
                    var errors = DisplayProfileValidator.Validate(profile);
                    if (errors.Count > 0)
                        return finalResult = BeforeMutation(ProfileApplyStatus.FailedBeforeMutation,
                            "Stored profile validation failed.", errors);
                    _logger.LogDebug("PROFILE txn={TransactionId} profile validation succeeded for {ProfileName} ({ProfileId}).",
                        context.TransactionId, profile.Name, profile.Id);
                    var snapshot = await displays.GetDisplaysAsync(cancellationToken);
                    known = snapshot.KnownDisplays.Select(item => item.Display).ToArray();
                    var missingRegistry = profile.Displays.Where(target => target.Enabled
                        && known.All(item => item.Id != target.DisplayId)).ToArray();
                    if (missingRegistry.Length > 0)
                        return finalResult = BeforeMutation(ProfileApplyStatus.Unavailable,
                            "One or more required persistent display identities are unknown.",
                            missingRegistry.Select(item => $"Required display {item.DisplayId} is unknown."));
                    _logger.LogDebug("PROFILE txn={TransactionId} identity availability preflight succeeded.",
                        context.TransactionId);
                }
                catch (DisplayProfileException exception)
                {
                    return finalResult = BeforeMutation(ProfileApplyStatus.FailedBeforeMutation,
                        "Profile application failed before native mutation.", [exception.Message]);
                }

                transitions.BeginProfileTransition();
                _logger.LogDebug(
                    "PROFILE txn={TransactionId} wallpaper profile-transition protection started for {ProfileName} ({ProfileId}).",
                    context.TransactionId, profile.Name, profile.Id);
                try
                {
                    finalResult = await applier.ApplyAsync(profile, known, context, cancellationToken);
                    return finalResult;
                }
                finally
                {
                    transitions.BeginPostApplyConvergence();
                    _logger.LogDebug(
                        "PROFILE txn={TransactionId} post-profile wallpaper convergence started for {ProfileName} ({ProfileId}).",
                        context.TransactionId, profile.Name, profile.Id);
                }
            }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning(
                "PROFILE txn={TransactionId} outcome={Outcome}; nativeMutationAttempted={NativeMutationAttempted}; rollbackAttempted={RollbackAttempted}; rollbackSucceeded={RollbackSucceeded}; finalTopologyVerified={FinalTopologyVerified}.",
                context.TransactionId, "Canceled", "unknown", "unknown", "unknown", "unknown");
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception,
                "PROFILE txn={TransactionId} outcome={Outcome}; nativeMutationAttempted={NativeMutationAttempted}; rollbackAttempted={RollbackAttempted}; rollbackSucceeded={RollbackSucceeded}; finalTopologyVerified={FinalTopologyVerified}.",
                context.TransactionId, "Exception", "unknown", "unknown", "unknown", "unknown");
            throw;
        }
        finally
        {
            if (finalResult is not null)
            {
                _logger.Log(finalResult.Status == ProfileApplyStatus.RollbackFailed ? LogLevel.Critical
                        : finalResult.Succeeded ? LogLevel.Information : LogLevel.Warning,
                    "PROFILE txn={TransactionId} outcome={Outcome}; nativeMutationAttempted={NativeMutationAttempted}; rollbackAttempted={RollbackAttempted}; rollbackSucceeded={RollbackSucceeded}; finalTopologyVerified={FinalTopologyVerified}.",
                    context.TransactionId, finalResult.Status, finalResult.NativeMutationAttempted,
                    finalResult.RollbackAttempted, finalResult.RollbackSucceeded, finalResult.FinalTopologyVerified);
            }
        }
    }

    private static void ThrowIfInvalid(DisplayProfile profile)
    {
        var errors = DisplayProfileValidator.Validate(profile);
        if (errors.Count > 0) throw new DisplayProfileException(string.Join(Environment.NewLine, errors));
    }

    private static ProfileApplyResult BeforeMutation(ProfileApplyStatus status, string outcome,
        IEnumerable<string> diagnostics) => new(status,
    [
        "Requested profile outcome: " + outcome,
        "Native mutation attempted: no.",
        "Rollback attempted: no.",
        "Rollback succeeded: not applicable.",
        "Final verified topology status: no topology mutation was attempted by DisplayCore.",
        .. diagnostics
    ]);
}
