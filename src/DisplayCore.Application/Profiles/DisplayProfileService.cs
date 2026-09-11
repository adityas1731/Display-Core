using DisplayCore.Application.Displays;
using DisplayCore.Application.Diagnostics;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Application.Profiles;

public sealed class DisplayProfileService(IDisplayProvider displays, IDisplayProfileStore store,
    IDisplayProfileApplier applier, IProfileTransitionCoordinator transitions, TimeProvider? timeProvider = null,
    ILogger<DisplayProfileService>? logger = null,
    IProfileHotkeyDependencies? hotkeyDependencies = null) : IDisplayProfileService
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ILogger<DisplayProfileService> _logger = FailureIsolatedLogger.Wrap(logger);

    public async Task<IReadOnlyList<DisplayProfile>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var session = await store.OpenAsync(cancellationToken);
        return session.Profiles.OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public Task<DisplayProfile> CaptureAsync(string name, CancellationToken cancellationToken = default) =>
        CaptureCoreAsync(name, null, cancellationToken);

    public Task<DisplayProfile> CaptureSelectedAsync(string name, IReadOnlySet<DisplayIdentity> selected,
        CancellationToken cancellationToken = default) => CaptureCoreAsync(name,
            selected?.ToHashSet() ?? throw new ArgumentNullException(nameof(selected)), cancellationToken);

    private async Task<DisplayProfile> CaptureCoreAsync(string name, IReadOnlySet<DisplayIdentity>? selected,
        CancellationToken cancellationToken)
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
            if (selected is not null && (selected.Count == 0
                || selected.Any(id => active.All(entry => entry.Identity!.Id != id))))
                throw new DisplayProfileException("Select at least one currently active display.");
            if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 100 || name.Any(char.IsControl))
                throw new DisplayProfileException("Use a unique profile name of 1–100 characters without control characters.");
            var now = _time.GetUtcNow();
            var targets = active.Select(entry => new DisplayProfileTarget(entry.Identity!.Id!.Value, true,
                entry.Display.IsPrimary, entry.Display.Position, entry.Display.Resolution, entry.Display.RefreshRate,
                entry.Display.Orientation)).ToList();

            if (selected is not null)
            {
                var primary = targets.Where(t => selected.Contains(t.DisplayId)).OrderByDescending(t => t.Primary)
                    .ThenBy(t => t.Position.X).ThenBy(t => t.Position.Y).ThenBy(t => t.DisplayId.Value).First();
                targets = targets.Select(t => t with
                {
                    Enabled = selected.Contains(t.DisplayId),
                    Primary = t.DisplayId == primary.DisplayId,
                    Position = new(checked(t.Position.X - primary.Position.X), checked(t.Position.Y - primary.Position.Y))
                }).ToList();
            }

            var available = targets.Select(target => target.DisplayId).ToHashSet();
            foreach (var known in snapshot.KnownDisplays.Where(item => !available.Contains(item.Display.Id)))
            {
                var prior = session.Profiles.OrderByDescending(profile => profile.UpdatedAt)
                    .SelectMany(profile => profile.Displays).FirstOrDefault(target => target.DisplayId == known.Display.Id);
                if (prior is not null) targets.Add(prior with { Enabled = false, Primary = false });
            }

            targets = DisplayProfileTopology.NormalizeTargets(targets).ToList();
            var profile = new DisplayProfile(Guid.NewGuid(), name.Trim(), targets, now, now);
            ThrowIfInvalid(profile);
            var candidateTopology = DisplayProfileTopology.Create(profile.Displays);
            var duplicate = session.Profiles.FirstOrDefault(existing =>
                candidateTopology.IsEquivalentTo(DisplayProfileTopology.Create(existing.Displays)));
            if (duplicate is not null) throw new DuplicateDisplayProfileException(duplicate);
            if (session.Profiles.Any(existing => string.Equals(existing.Name, profile.Name,
                    StringComparison.OrdinalIgnoreCase)))
                throw new DisplayProfileException("Use a unique profile name of 1–100 characters without control characters.");
            var updated = session.Profiles.Append(profile).ToArray();
            await session.SaveAsync(updated, cancellationToken);
            _logger.LogInformation("Captured display profile {ProfileName} ({ProfileId}) with {EnabledDisplayCount} enabled displays.",
                profile.Name, profile.Id, profile.Displays.Count(target => target.Enabled));
            return profile;
        }
        finally { _gate.Release(); }
    }

    public async Task<ProfileDeletionImpact> GetDeleteImpactAsync(Guid id,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var session = await store.OpenAsync(cancellationToken);
            if (session.Profiles.All(profile => profile.Id != id))
                throw new DisplayProfileException("Profile was not found.");
            return new(hotkeyDependencies?.CountForProfile(id) ?? 0);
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
            var original = session.Profiles.ToArray();
            await session.SaveAsync(original.Where(profile => profile.Id != id).ToArray(), cancellationToken);
            try
            {
                if (hotkeyDependencies is not null)
                    await hotkeyDependencies.RemoveForProfileAsync(id, cancellationToken);
            }
            catch
            {
                await session.SaveAsync(original, CancellationToken.None);
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<DisplayProfile> RenameAsync(Guid id, string name,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var session = await store.OpenAsync(cancellationToken);
            var profile = session.Profiles.SingleOrDefault(item => item.Id == id)
                ?? throw new DisplayProfileException("Profile was not found.");
            var normalized = name?.Trim() ?? "";
            if (normalized.Length is 0 or > 100 || normalized.Any(char.IsControl)
                || session.Profiles.Any(item => item.Id != id
                    && string.Equals(item.Name, normalized, StringComparison.OrdinalIgnoreCase)))
                throw new DisplayProfileException("Use a unique profile name of 1–100 characters without control characters.");
            var renamed = profile with { Name = normalized, UpdatedAt = _time.GetUtcNow() };
            await session.SaveAsync(session.Profiles.Select(item => item.Id == id ? renamed : item).ToArray(),
                cancellationToken);
            return renamed;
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
