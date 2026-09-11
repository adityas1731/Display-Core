using System.Text.Json;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Diagnostics;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Wallpapers;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Application.Wallpapers;

/// <summary>Serial reconciliation. Topology epochs protect saved intent; confirmed stable observations capture manual changes.</summary>
public sealed class WallpaperReconciliationService(IDisplayProvider discovery, IWallpaperProvider wallpapers,
    IWallpaperStore store, TimeProvider? timeProvider = null, IWallpaperDecisionSink? decisions = null,
    ILogger<WallpaperReconciliationService>? logger = null) : IDisplayProvider
{
    private const int RequiredConvergedReads = 3;
    private const int RequiredManualReads = 2;
    private static readonly TimeSpan RequiredManualObservationSpan = TimeSpan.FromSeconds(6);
    private const int MaximumRestoreAttempts = 3;
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<DisplayIdentity, RestoreOperation> _operations = [];
    private readonly Dictionary<DisplayIdentity, ManualCandidate> _manualCandidates = [];
    private string? _topology;
    private long _topologySince;
    private bool _protectingTopology;
    private int _convergedReads;
    private int _profileTransitionRequested;
    private int _transientWarningsRequested;
    private volatile bool _showTransientWarnings;
    private readonly ILogger<WallpaperReconciliationService> _logger = FailureIsolatedLogger.Wrap(logger);

    private sealed class RestoreOperation
    {
        public int Attempts;
        public bool AwaitingConfirmation;
        public bool Confirmed;
        public int ConfirmationReads;
        public string? Warning;
    }

    private sealed class ManualCandidate(string? path, long firstSeen)
    {
        public string? Path { get; } = path;
        public long FirstSeen { get; } = firstSeen;
        public int Reads { get; set; } = 1;
    }

    public static bool IsEligible(DisplayEntry entry) => entry.Display.IsActive && entry.Identity is
    {
        Id: not null, Result: IdentityResult.New or IdentityResult.Matched,
        Confidence: IdentityConfidence.Exact or IdentityConfidence.Strong
    };

    public async Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (Interlocked.Exchange(ref _profileTransitionRequested, 0) != 0)
            {
                _topology = null;
                BeginProtection();
            }
            if (Interlocked.Exchange(ref _transientWarningsRequested, 0) != 0)
                _showTransientWarnings = true;
            WriteDecision(new(_time.GetUtcNow(), null, null, null, _topology ?? "{}", null, null, null, null, null,
                "Discovery start", "Starting display discovery and identity reconciliation.", _protectingTopology,
                _operations.Values.Sum(operation => operation.Attempts)));
            DisplaySnapshot snapshot;
            try { snapshot = await discovery.GetDisplaysAsync(cancellationToken); }
            catch { ResetTopology(); throw; }

            var signature = Topology(snapshot);
            var changed = signature != _topology;
            if (changed)
            {
                _topology = signature;
                _topologySince = _time.GetTimestamp();
                BeginProtection();
            }
            var settled = !changed && _time.GetElapsedTime(_topologySince) >= TimeSpan.FromSeconds(2);
            foreach (var entry in snapshot.Displays)
                WriteDecision(new(_time.GetUtcNow(), entry.Identity?.Id, entry.Display.Name, entry.Identity?.Confidence.ToString(),
                    signature, null, null, null, null, null, "Identity resolved",
                    entry.Identity is null ? "No persistent identity resolution."
                        : $"{entry.Identity.Result} at {entry.Identity.Confidence} confidence.",
                    _protectingTopology, 0));

            WallpaperInspection inspection;
            try { inspection = await wallpapers.InspectAsync(snapshot.Displays, cancellationToken); }
            catch (WallpaperException exception)
            {
                _logger.LogError(exception, "Wallpaper inspection failed.");
                ResetTopology();
                return Unavailable(snapshot, exception.Message);
            }

            try
            {
                await using var session = await store.OpenAsync(cancellationToken);
                var assignments = session.Assignments.ToDictionary(a => a.DisplayId);
                if (changed) EnsureOperations(session.Assignments);

                var observations = snapshot.Displays.ToDictionary(
                    e => e.Display.EnumerationId,
                    e => SingleObservation(e, inspection));
                foreach (var entry in snapshot.Displays)
                {
                    var observation = observations[entry.Display.EnumerationId];
                    WriteDecision(new(_time.GetUtcNow(), entry.Identity?.Id, entry.Display.Name, entry.Identity?.Confidence.ToString(),
                        signature, observation.MonitorId, observation.MappingEvidence, observation.Path, null, null,
                        observation.MonitorId is null ? "Mapping unavailable" : "Mapping ready",
                        observation.MonitorId is null ? observation.Warning ?? observation.MappingEvidence
                            : "A unique attached IDesktopWallpaper monitor is available.", _protectingTopology, 0));
                }

                // Two or more trusted assignments diverging together is topology churn, not plausible
                // independent user intent. Re-enter protection even if Windows reports it late.
                var correlatedDivergence = settled && inspection.CanManage && snapshot.Displays.Count(e =>
                {
                    if (!IsEligible(e) || e.Identity?.Id is not { } id || !assignments.TryGetValue(id, out var saved)
                        || saved.Path is null || !wallpapers.FileExists(saved.Path)) return false;
                    var current = observations[e.Display.EnumerationId];
                    return current.State is WallpaperReadState.Image or WallpaperReadState.NoImage
                        && !SamePath(saved.Path, current.Path);
                }) >= 2;
                var restartedProtection = correlatedDivergence && !_protectingTopology;
                    if (restartedProtection)
                    {
                        _logger.LogWarning("A correlated late Windows wallpaper overwrite was detected; protected assignments will be restored.");
                    BeginProtection();
                    EnsureOperations(assignments.Values);
                }

                WriteDecision(new(_time.GetUtcNow(), null, null, null, signature, null, null, null, null, null,
                    "Reconcile", changed ? "Topology changed; trusted assignments protected."
                        : restartedProtection ? "Correlated wallpaper divergence; topology protection restarted."
                        : correlatedDivergence ? "Correlated wallpaper divergence is contained by topology protection."
                        : settled ? "Stable topology observation." : "Topology is settling.",
                    _protectingTopology, _operations.Values.Sum(o => o.Attempts)));

                var dirty = false;
                var entries = new List<DisplayEntry>();
                var converged = true;

                foreach (var entry in snapshot.Displays)
                {
                    var current = observations[entry.Display.EnumerationId];
                    var eligible = IsEligible(entry);
                    var id = entry.Identity?.Id;
                    var saved = id.HasValue ? assignments.GetValueOrDefault(id.Value) : null;
                    var state = WallpaperRestoreState.Current;
                    string? warning = current.State == WallpaperReadState.Transient && !_showTransientWarnings
                        ? null
                        : current.Warning ?? inspection.Warning;
                    var action = "No-op";
                    var reason = "Current wallpaper equals the trusted assignment.";
                    var entryConverged = true;

                    if (!eligible)
                    {
                        state = WallpaperRestoreState.Ineligible;
                        action = "Unresolved";
                        reason = "Identity is not Strong/Exact and uniquely resolved.";
                    }
                    else if (current.State == WallpaperReadState.Transient)
                    {
                        state = WallpaperRestoreState.Pending;
                        action = "Retry";
                        reason = current.Warning ?? "Windows has not exposed a usable wallpaper monitor mapping yet.";
                        entryConverged = false;
                    }
                    else if (!inspection.CanManage || current.State is WallpaperReadState.Unavailable or WallpaperReadState.Unmapped)
                    {
                        state = WallpaperRestoreState.Unavailable;
                        action = "Unresolved";
                        reason = inspection.Warning ?? current.Warning ?? "Wallpaper API or mapping is unavailable.";
                        entryConverged = false;
                    }
                    else if (saved?.Path is { } storedPath && !wallpapers.FileExists(storedPath))
                    {
                        state = WallpaperRestoreState.Blocked;
                        warning = "Saved wallpaper file is missing or inaccessible; assignment retained: " + storedPath;
                        reason = warning;
                        _operations.TryAdd(id!.Value, new());
                    }
                    else if (_protectingTopology && saved is not null)
                    {
                        var operation = GetOperation(id!.Value);
                        if (saved.Path is null)
                        {
                            state = WallpaperRestoreState.NoImage;
                            reason = "A no-image choice is retained; T005 does not issue a global clear operation.";
                        }
                        else if (SamePath(saved.Path, current.Path))
                        {
                            state = operation.Attempts > 0 ? WallpaperRestoreState.Restored : WallpaperRestoreState.Current;
                            if (!operation.Confirmed)
                            {
                                var now = _time.GetUtcNow();
                                saved = saved with { LastConfirmed = now, LastRestored = operation.Attempts > 0 ? now : saved.LastRestored };
                                assignments[id.Value] = saved;
                                dirty = true;
                            }
                            operation.AwaitingConfirmation = false;
                            operation.ConfirmationReads = 0;
                            operation.Confirmed = true;
                            operation.Warning = null;
                            reason = operation.Attempts > 0 ? "Restore read back successfully." : "Trusted assignment is already current.";
                        }
                        else if (operation.AwaitingConfirmation)
                        {
                            operation.ConfirmationReads++;
                            entryConverged = false;
                            state = operation.ConfirmationReads >= 3 ? WallpaperRestoreState.Blocked : WallpaperRestoreState.Pending;
                            warning = state == WallpaperRestoreState.Blocked
                                ? "Windows did not confirm the restore; saved assignment remains protected."
                                : "Waiting for Windows to confirm the applied wallpaper; saved assignment protected.";
                            reason = warning;
                        }
                        else if (operation.Warning is not null || operation.Attempts >= MaximumRestoreAttempts)
                        {
                            entryConverged = false;
                            state = WallpaperRestoreState.Blocked;
                            warning = operation.Warning ?? "Restore attempt limit reached; saved assignment remains protected.";
                            reason = warning;
                        }
                        else
                        {
                            entryConverged = false;
                            operation.Attempts++;
                            operation.AwaitingConfirmation = true;
                            operation.Confirmed = false;
                            operation.ConfirmationReads = 0;
                            action = "Restore";
                            reason = operation.Attempts == 1
                                ? settled ? "Topology protection requires the trusted assignment."
                                    : "Trusted identity and mapping are ready; protected first-pass restore before topology convergence."
                                : "Windows diverged after a confirmed restore; reapplying within the bounded epoch limit.";
                            try
                            {
                                WriteDecision(new(_time.GetUtcNow(), id, entry.Display.Name, entry.Identity?.Confidence.ToString(),
                                    signature, current.MonitorId, current.MappingEvidence, current.Path, saved.Path,
                                    WallpaperRestoreState.Pending, "SetWallpaper call", reason, true, operation.Attempts));
                                await wallpapers.ApplyAsync(entry, saved.Path, cancellationToken);
                                _logger.LogInformation(
                                    "Wallpaper assignment restored for {DisplayName} ({DisplayCoreId}); file={WallpaperFile}; attempt={Attempt}.",
                                    entry.Display.Name, id, SafeFileName(saved.Path), operation.Attempts);
                                WriteDecision(new(_time.GetUtcNow(), id, entry.Display.Name, entry.Identity?.Confidence.ToString(),
                                    signature, current.MonitorId, current.MappingEvidence, current.Path, saved.Path,
                                    WallpaperRestoreState.Pending, "SetWallpaper complete",
                                    "IDesktopWallpaper.SetWallpaper returned successfully; awaiting readback.", true, operation.Attempts));
                                state = WallpaperRestoreState.Pending;
                            }
                            catch (WallpaperTransientException exception)
                            {
                                _logger.LogDebug(exception,
                                    "Wallpaper restore mapping is temporarily unavailable for {DisplayName}; the bounded convergence window will retry.",
                                    entry.Display.Name);
                                operation.Attempts--;
                                operation.AwaitingConfirmation = false;
                                warning = _showTransientWarnings ? exception.Message : null;
                                state = WallpaperRestoreState.Pending;
                                action = "Retry";
                                reason = exception.Message;
                            }
                            catch (WallpaperException exception)
                            {
                                _logger.LogError(exception,
                                    "Wallpaper restore failed for {DisplayName} ({DisplayCoreId}); file={WallpaperFile}.",
                                    entry.Display.Name, id, SafeFileName(saved.Path));
                                operation.AwaitingConfirmation = false;
                                operation.Warning = exception.Message;
                                warning = exception.Message;
                                state = WallpaperRestoreState.Blocked;
                                reason = exception.Message;
                            }
                        }
                    }
                    else if (!settled)
                    {
                        state = WallpaperRestoreState.Settling;
                        reason = "Topology signature has not produced a settled observation yet.";
                        entryConverged = false;
                    }
                    else if (_protectingTopology)
                    {
                        // There is no prior trusted assignment to defend. Wait until the initial
                        // topology epoch has converged, then use the normal confirmed-candidate path.
                        state = WallpaperRestoreState.Settling;
                        reason = "Initial topology protection is completing before first capture.";
                    }
                    else
                    {
                        var observedPath = current.State == WallpaperReadState.NoImage ? null : current.Path;
                        if (observedPath is not null && (!Path.IsPathFullyQualified(observedPath) || !wallpapers.FileExists(observedPath)))
                        {
                            state = WallpaperRestoreState.Blocked;
                            warning = "Current wallpaper path is not an accessible absolute file; assignment unchanged.";
                            reason = warning;
                        }
                        else if (saved is null && observedPath is null)
                        {
                            state = WallpaperRestoreState.NoImage;
                            reason = "No image is selected and no assignment exists.";
                        }
                        else if (saved is not null && SamePath(saved.Path, observedPath))
                        {
                            _manualCandidates.Remove(id!.Value);
                            state = saved.Path is null ? WallpaperRestoreState.NoImage : WallpaperRestoreState.Current;
                        }
                        else
                        {
                            var candidate = ObserveCandidate(id!.Value, observedPath);
                            if (candidate.Reads < RequiredManualReads
                                || _time.GetElapsedTime(candidate.FirstSeen) < RequiredManualObservationSpan)
                            {
                                state = WallpaperRestoreState.Candidate;
                                reason = "Differing wallpaper is a manual-change candidate; awaiting repeated observations spanning the stable confirmation window.";
                            }
                            else
                            {
                                saved = new(id.Value, observedPath, saved?.FirstAssigned ?? _time.GetUtcNow(), _time.GetUtcNow(), saved?.LastRestored);
                                assignments[id.Value] = saved;
                                _manualCandidates.Remove(id.Value);
                                dirty = true;
                                state = WallpaperRestoreState.Captured;
                                action = "Capture";
                                reason = "The same differing wallpaper was observed twice on a stable mapping with no restore pending.";
                                _logger.LogInformation(
                                    "Wallpaper assignment captured for {DisplayName} ({DisplayCoreId}); file={WallpaperFile}.",
                                    entry.Display.Name, id, SafeFileName(observedPath));
                            }
                        }
                    }

                    converged &= entryConverged;
                    WriteDecision(new(_time.GetUtcNow(), id, entry.Display.Name, entry.Identity?.Confidence.ToString(), signature,
                        current.MonitorId, current.MappingEvidence, current.Path, saved?.Path, state, action, reason,
                        _protectingTopology, id.HasValue && _operations.TryGetValue(id.Value, out var logged) ? logged.Attempts : 0));
                    entries.Add(Decorate(entry, new(current.Path, saved, current.MappingEvidence, eligible, state, warning), inspection.Position));
                }

                if (_protectingTopology && settled)
                {
                    _convergedReads = converged ? _convergedReads + 1 : 0;
                    if (_convergedReads >= RequiredConvergedReads)
                    {
                        _protectingTopology = false;
                        _showTransientWarnings = false;
                        _operations.Clear();
                        _manualCandidates.Clear();
                    }
                }

                if (dirty) await session.SaveAsync(assignments.Values.OrderBy(a => a.DisplayId.Value).ToArray(), cancellationToken);
                var warnings = entries.Select(e => e.Wallpaper?.Warning).Where(w => w is not null).Cast<string>().Distinct();
                return snapshot with { Displays = entries.AsReadOnly(), Warnings = snapshot.Warnings.Concat(warnings).ToArray() };
            }
            catch (WallpaperException exception)
            {
                _logger.LogError(exception, "Wallpaper persistence or reconciliation failed.");
                ResetTopology();
                return Unavailable(snapshot, exception.Message);
            }
        }
        finally { _gate.Release(); }
    }

    public void BeginProfileTransition()
    {
        _logger.LogInformation("Wallpaper protection requested for a display profile transition.");
        Interlocked.Exchange(ref _profileTransitionRequested, 1);
    }

    public void BeginConnectionTransition()
    {
        _logger.LogInformation("Wallpaper protection requested for a display, reconnect, or resume transition.");
        _showTransientWarnings = false;
        Interlocked.Exchange(ref _profileTransitionRequested, 1);
    }

    public void ExposeTransientWarnings()
    {
        _logger.LogWarning("Wallpaper convergence reached its final bounded attempt; unresolved native mappings will now be reported.");
        Interlocked.Exchange(ref _transientWarningsRequested, 1);
    }

    private ManualCandidate ObserveCandidate(DisplayIdentity id, string? path)
    {
        if (_manualCandidates.TryGetValue(id, out var candidate) && SamePath(candidate.Path, path)) candidate.Reads++;
        else _manualCandidates[id] = candidate = new(path, _time.GetTimestamp());
        return candidate;
    }

    private RestoreOperation GetOperation(DisplayIdentity id)
    {
        if (!_operations.TryGetValue(id, out var operation)) _operations[id] = operation = new();
        return operation;
    }

    private void EnsureOperations(IEnumerable<WallpaperAssignment> assignments)
    {
        foreach (var assignment in assignments) _operations.TryAdd(assignment.DisplayId, new());
    }

    private void BeginProtection()
    {
        _protectingTopology = true;
        _showTransientWarnings = false;
        _convergedReads = 0;
        _operations.Clear();
        _manualCandidates.Clear();
    }

    private void ResetTopology()
    {
        _topology = null;
        _showTransientWarnings = false;
        BeginProtection();
    }

    private void WriteDecision(WallpaperDecision decision)
    {
        try { decisions?.Write(decision); }
        catch { /* diagnostics must never affect reconciliation */ }
        _logger.LogDebug(
            "Wallpaper decision: action={Action}; display={DisplayName}; displayCoreId={DisplayCoreId}; state={State}; reason={Reason}.",
            decision.Action, decision.FriendlyName, decision.DisplayId,
            decision.State, SafeReason(decision));
    }

    private static string SafeFileName(string? path) => string.IsNullOrWhiteSpace(path)
        ? "(no image)"
        : Path.GetFileName(path);

    private static string SafeReason(WallpaperDecision decision)
    {
        var reason = decision.Reason;
        foreach (var path in new[] { decision.CurrentPath, decision.SavedPath }.Where(path => !string.IsNullOrWhiteSpace(path)))
            reason = reason.Replace(path!, SafeFileName(path), StringComparison.OrdinalIgnoreCase);
        return reason;
    }

    private static WallpaperObservation SingleObservation(DisplayEntry entry, WallpaperInspection inspection)
    {
        var matches = inspection.Observations.Where(o => o.EnumerationId == entry.Display.EnumerationId).ToArray();
        return matches.Length == 1 ? matches[0]
            : new(entry.Display.EnumerationId, WallpaperReadState.Unmapped, null, "Missing or duplicate snapshot mapping.");
    }

    private static bool SamePath(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string Topology(DisplaySnapshot snapshot) => JsonSerializer.Serialize(snapshot.Displays.Select(e => new
    {
        Id = e.Identity?.Id, Eligible = IsEligible(e), e.Display.DeviceIdentity, e.Display.IsActive,
        e.Display.Position, e.Display.Resolution, e.Display.Orientation, e.ConnectionEvidence
    }).OrderBy(e => e.DeviceIdentity, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Id?.Value).ToArray());

    private static DisplaySnapshot Unavailable(DisplaySnapshot snapshot, string warning) => snapshot with
    {
        Displays = snapshot.Displays.Select(e => Decorate(e, new(null, null, "Unavailable", IsEligible(e), WallpaperRestoreState.Unavailable, warning), "Unavailable")).ToArray(),
        Warnings = snapshot.Warnings.Append("Wallpaper: " + warning).ToArray()
    };

    private static DisplayEntry Decorate(DisplayEntry entry, KnownWallpaperState state, string position) => entry with
    {
        Wallpaper = state,
        Diagnostics = entry.Diagnostics.Concat(new DiagnosticField[]
        {
            new("Current wallpaper", state.CurrentPath ?? "No image / unavailable (see state)"),
            new("Saved wallpaper", state.Saved is null ? "No saved assignment" : state.Saved.Path ?? "No image (user choice)"),
            new("Wallpaper mapping", state.MappingEvidence),
            new("Wallpaper identity eligibility", $"{entry.Identity?.Confidence.ToString() ?? "Unresolved"}; {(state.Eligible ? "eligible" : "ineligible")}; requires Strong or Exact"),
            new("Wallpaper restore state", state.RestoreState.ToString()),
            new("Wallpaper position (global, unchanged)", position),
            new("Last wallpaper warning", state.Warning ?? "None")
        }).ToArray()
    };
}
