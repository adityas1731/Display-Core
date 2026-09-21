using System.ComponentModel;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;
using DisplayCore.Platform.Windows.Displays;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Platform.Windows.Profiles;

internal sealed record CcdProfileEndpoint(CcdNative.PathInfo[] Routes, DisplayObservation Observation);
internal sealed record CcdProfileTopology(IReadOnlyList<CcdProfileEndpoint> Endpoints);

internal interface ICcdProfileApi
{
    CcdProfileTopology Read(CancellationToken cancellationToken);
    int Set(CcdNative.PathInfo[] paths, CcdNative.ModeInfo[] modes, uint flags);
}

public sealed class WindowsDisplayProfileApplier : IDisplayProfileApplier
{
    private const int DefaultVerificationAttempts = 3;
    private static readonly TimeSpan DefaultVerificationDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan DefaultRecoveryTimeout = TimeSpan.FromSeconds(10);
    private readonly ICcdProfileApi _api;
    private readonly IDisplayProvider _verification;
    private readonly TimeProvider _time;
    private readonly int _verificationAttempts;
    private readonly TimeSpan _verificationDelay;
    private readonly TimeSpan _recoveryTimeout;
    private readonly ILogger<WindowsDisplayProfileApplier> _logger;

    public WindowsDisplayProfileApplier(ILogger<WindowsDisplayProfileApplier>? logger = null)
        : this(new NativeCcdProfileApi(), new WindowsDisplayProvider(), TimeProvider.System,
            DefaultVerificationAttempts, DefaultVerificationDelay, DefaultRecoveryTimeout, logger) { }

    internal WindowsDisplayProfileApplier(ICcdProfileApi api, IDisplayProvider verification, TimeProvider time,
        ILogger<WindowsDisplayProfileApplier>? logger = null)
        : this(api, verification, time, DefaultVerificationAttempts, TimeSpan.Zero, DefaultRecoveryTimeout, logger) { }

    internal WindowsDisplayProfileApplier(ICcdProfileApi api, IDisplayProvider verification, TimeProvider time,
        int verificationAttempts, TimeSpan verificationDelay, TimeSpan recoveryTimeout,
        ILogger<WindowsDisplayProfileApplier>? logger = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(verificationAttempts, 1);
        if (verificationDelay < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(verificationDelay));
        if (recoveryTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(recoveryTimeout));
        _api = api;
        _verification = verification;
        _time = time;
        _verificationAttempts = verificationAttempts;
        _verificationDelay = verificationDelay;
        _recoveryTimeout = recoveryTimeout;
        _logger = FailureIsolatedLogger.Wrap(logger);
    }

    public async Task<ProfileApplyResult> ApplyAsync(DisplayProfile profile, IReadOnlyList<KnownDisplay> knownDisplays,
        DisplayProfileApplyContext context, CancellationToken cancellationToken = default)
    {
        var transactionId = context.TransactionId;
        _logger.LogInformation(
            "PROFILE txn={TransactionId} profile={ProfileName} profileId={ProfileId} enabledDisplays={EnabledDisplayCount} requested.",
            transactionId, profile.Name, profile.Id, profile.Displays.Count(target => target.Enabled));
        try
        {
            var result = await ApplyTransactionAsync(profile, knownDisplays, transactionId, cancellationToken);
            _logger.Log(result.Status == ProfileApplyStatus.RollbackFailed ? LogLevel.Critical
                    : result.Succeeded ? LogLevel.Information : LogLevel.Warning,
                "PROFILE txn={TransactionId} outcome={Outcome}; nativeMutationAttempted={NativeMutationAttempted}; rollbackAttempted={RollbackAttempted}; rollbackSucceeded={RollbackSucceeded}; finalTopologyVerified={FinalTopologyVerified}.",
                transactionId, result.Status, result.NativeMutationAttempted, result.RollbackAttempted,
                result.RollbackSucceeded, result.FinalTopologyVerified);
            return result;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception,
                "PROFILE txn={TransactionId} outcome={Outcome}; nativeMutationAttempted={NativeMutationAttempted}; rollbackAttempted={RollbackAttempted}; rollbackSucceeded={RollbackSucceeded}; finalTopologyVerified={FinalTopologyVerified}.",
                transactionId, "Exception", "unknown", "unknown", "unknown", "unknown");
            throw;
        }
    }

    private async Task<ProfileApplyResult> ApplyTransactionAsync(DisplayProfile profile,
        IReadOnlyList<KnownDisplay> knownDisplays, string transactionId, CancellationToken cancellationToken)
    {
        var modelErrors = DisplayProfileValidator.Validate(profile);
        if (modelErrors.Count > 0) return BeforeMutation(ProfileApplyStatus.FailedBeforeMutation,
            "Requested profile is invalid.", modelErrors);
        var preparation = Prepare(profile, knownDisplays, transactionId, cancellationToken);
        if (preparation.Configuration is null)
        {
            _logger.LogWarning("PROFILE txn={TransactionId} preflight failed with status {Status}: {Diagnostics}",
                transactionId, preparation.Status, string.Join(" | ", preparation.Diagnostics));
            return BeforeMutation(preparation.Status, "Requested profile preflight failed.", preparation.Diagnostics);
        }
        _logger.LogDebug("PROFILE txn={TransactionId} preflight succeeded.", transactionId);

        DisplaySnapshot before;
        try
        {
            before = await _verification.GetDisplaysAsync(cancellationToken);
            var alreadyCurrent = Verify(profile, knownDisplays, before);
            if (alreadyCurrent.Status == ProfileApplyStatus.Applied)
                return new(ProfileApplyStatus.Applied, Summary("The requested profile already matches the verified active topology.",
                    mutation: false, rollback: false, rollbackSucceeded: false, final: "Requested topology verified; no mutation required."),
                    FinalTopologyVerified: true);
        }
        catch (DisplayDiscoveryException exception)
        {
            return BeforeMutation(ProfileApplyStatus.FailedBeforeMutation,
                "Rollback baseline discovery failed; requested profile was not applied.", [exception.Message]);
        }

        var baseline = CaptureRecoveryProfile(before, knownDisplays);
        if (baseline.Profile is null)
            return BeforeMutation(ProfileApplyStatus.FailedBeforeMutation,
                "A trustworthy rollback baseline could not be captured; requested profile was not applied.", baseline.Diagnostics);
        _logger.LogInformation("PROFILE txn={TransactionId} rollback baseline captured with {ActiveDisplayCount} active displays.",
            transactionId, baseline.Profile.Displays.Count(target => target.Enabled));

        var configuration = preparation.Configuration;
        int result;
        _logger.LogDebug("CCD txn={TransactionId} requested SDC_VALIDATE starting; paths={PathCount}; modes={ModeCount}; flags=0x{Flags:X}.",
            transactionId, configuration.Paths.Length, configuration.Modes.Length, ValidationFlags);
        try { result = _api.Set(configuration.Paths, configuration.Modes, ValidationFlags); }
        catch (Exception exception) when (exception is Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        {
            _logger.LogError(exception, "CCD txn={TransactionId} requested SDC_VALIDATE was unavailable.", transactionId);
            return BeforeMutation(ProfileApplyStatus.FailedBeforeMutation,
                "Requested topology failed native validation before mutation.", ["SetDisplayConfig validation was unavailable: " + exception.Message]);
        }
        if (result != 0)
        {
            _logger.LogError("CCD txn={TransactionId} requested SDC_VALIDATE failed; returnCode={ReturnCode}.",
                transactionId, result);
            return BeforeMutation(ProfileApplyStatus.FailedBeforeMutation,
                "Requested topology failed native validation before mutation.", [$"SetDisplayConfig validation failed: {Message(result)}"]);
        }
        _logger.LogInformation("CCD txn={TransactionId} requested SDC_VALIDATE succeeded; returnCode={ReturnCode}.",
            transactionId, result);
        cancellationToken.ThrowIfCancellationRequested();

        // From this assignment onward, any outcome is treated as potentially mutating Windows.
        var mutationAttempted = true;
        try
        {
            _logger.LogInformation("CCD txn={TransactionId} requested SDC_APPLY starting; flags=0x{Flags:X}.",
                transactionId, ApplyFlags);
            result = _api.Set(configuration.Paths, configuration.Modes, ApplyFlags);
            if (result != 0)
            {
                _logger.LogWarning("CCD txn={TransactionId} requested SDC_APPLY returned uncertain error {ReturnCode}.",
                    transactionId, result);
                return await RecoverAsync(baseline.Profile, knownDisplays, transactionId,
                    $"SetDisplayConfig apply returned an uncertain failure: {Message(result)}");
            }
            _logger.LogInformation("CCD txn={TransactionId} requested SDC_APPLY succeeded; returnCode={ReturnCode}.",
                transactionId, result);

            var verification = await VerifyWithRetriesAsync(profile, knownDisplays, transactionId,
                "requested", cancellationToken);
            if (verification.Status == ProfileApplyStatus.Applied)
                return new(ProfileApplyStatus.Applied,
                    Summary("Requested profile applied and passed identity-based verification.", true, false, false,
                        "Requested topology verified.").Concat(verification.Diagnostics).ToArray(),
                    NativeMutationAttempted: true, FinalTopologyVerified: true);
            return await RecoverAsync(baseline.Profile, knownDisplays, transactionId,
                "Requested topology did not pass bounded post-apply verification.", verification.Diagnostics);
        }
        catch (Exception exception) when (mutationAttempted)
        {
            var kind = exception is OperationCanceledException
                ? "Caller cancellation arrived after native mutation began."
                : $"Unexpected failure after native mutation began: {exception.GetType().Name}: {exception.Message}";
            return await RecoverAsync(baseline.Profile, knownDisplays, transactionId, kind);
        }
    }

    private const uint ValidationFlags = CcdNative.UseSupplied | CcdNative.Validate | CcdNative.VirtualModeAware;
    private const uint ApplyFlags = CcdNative.UseSupplied | CcdNative.Apply | CcdNative.SaveToDatabase | CcdNative.VirtualModeAware;

    private sealed record PreparedConfiguration(CcdNative.PathInfo[] Paths, CcdNative.ModeInfo[] Modes);
    private sealed record PreparationResult(PreparedConfiguration? Configuration, ProfileApplyStatus Status,
        IReadOnlyList<string> Diagnostics);
    private sealed record RecoveryBaseline(DisplayProfile? Profile, IReadOnlyList<string> Diagnostics);

    private PreparationResult Prepare(DisplayProfile profile, IReadOnlyList<KnownDisplay> knownDisplays,
        string transactionId, CancellationToken cancellationToken)
    {
        CcdProfileTopology topology;
        try { topology = _api.Read(cancellationToken); }
        catch (DisplayDiscoveryException exception)
        { return new(null, ProfileApplyStatus.Unavailable, [exception.Message]); }
        _logger.LogDebug("CCD txn={TransactionId} resolved current topology with {EndpointCount} physical endpoints and {RouteCount} routes.",
            transactionId, topology.Endpoints.Count, topology.Endpoints.Sum(endpoint => endpoint.Routes.Length));
        foreach (var endpoint in topology.Endpoints)
        foreach (var route in endpoint.Routes)
            _logger.LogDebug(
                "CCD txn={TransactionId} route display={DisplayName}; sourceAdapter={SourceAdapter}; sourceId={SourceId}; targetAdapter={TargetAdapter}; targetId={TargetId}; active={Active}; available={Available}.",
                transactionId, endpoint.Observation.Display.Name, route.Source.Adapter, route.Source.Id,
                route.Target.Adapter, route.Target.Id, (route.Flags & CcdNative.PathActive) != 0,
                route.Target.Available != 0);

        var matching = new DisplayIdentityMatcher().Reconcile(topology.Endpoints.Select(endpoint => endpoint.Observation).ToArray(),
            knownDisplays, _time.GetUtcNow());
        var selected = new List<(DisplayProfileTarget Target, CcdProfileEndpoint Endpoint)>();
        foreach (var target in profile.Displays.Where(target => target.Enabled))
        {
            var indexes = matching.Resolutions.Select((resolution, index) => (resolution, index))
                .Where(item => item.resolution.Id == target.DisplayId
                    && item.resolution.Confidence is IdentityConfidence.Strong or IdentityConfidence.Exact)
                .Select(item => item.index).ToArray();
            if (indexes.Length == 0)
            {
                var ambiguous = matching.Resolutions.Any(resolution => resolution.Result == IdentityResult.Ambiguous
                    && resolution.Candidates.Contains(target.DisplayId));
                return new(null, ambiguous ? ProfileApplyStatus.Ambiguous : ProfileApplyStatus.Unavailable,
                    [ambiguous ? $"Required display {target.DisplayId} resolves ambiguously."
                        : UnavailableDisplayDiagnostic(target.DisplayId, knownDisplays)]);
            }
            if (indexes.Length != 1)
                return new(null, ProfileApplyStatus.Ambiguous,
                    [$"Required display {target.DisplayId} matched multiple CCD targets."]);
            _logger.LogDebug("PROFILE txn={TransactionId} identity preflight resolved displayCoreId={DisplayCoreId} to {DisplayName}.",
                transactionId, target.DisplayId, topology.Endpoints[indexes[0]].Observation.Display.Name);
            selected.Add((target, topology.Endpoints[indexes[0]]));
        }
        if (!TrySelectRoutes(selected, out var routes, out var routeError))
            return new(null, ProfileApplyStatus.FailedBeforeMutation, [routeError]);
        var (paths, modes) = BuildConfiguration(selected, routes);
        var graphErrors = ValidateConfiguration(paths, modes);
        return graphErrors.Count == 0
            ? new(new(paths, modes), ProfileApplyStatus.Applied, [])
            : new(null, ProfileApplyStatus.FailedBeforeMutation, graphErrors);
    }

    private static string UnavailableDisplayDiagnostic(DisplayIdentity id, IReadOnlyList<KnownDisplay> knownDisplays)
    {
        var known = knownDisplays.FirstOrDefault(display => display.Id == id);
        var name = SanitizeDiagnosticValue(known?.FriendlyName, "Unknown display");
        var connector = known?.LastConnection?.Connection.ToString() ?? DisplayConnection.Unknown.ToString();
        return $"Required display unavailable through CCD: displayId=\"{id}\" name=\"{name}\" connector=\"{connector}\".";
    }

    private static string SanitizeDiagnosticValue(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var normalized = new string(value.Trim().Where(character => !char.IsControl(character)).ToArray());
        return string.IsNullOrWhiteSpace(normalized) ? fallback : normalized.Replace('"', '\'');
    }

    private RecoveryBaseline CaptureRecoveryProfile(DisplaySnapshot snapshot, IReadOnlyList<KnownDisplay> known)
    {
        var active = snapshot.Displays.Where(entry => entry.Display.IsActive).ToArray();
        var diagnostics = new List<string>();
        if (active.Length == 0) diagnostics.Add("Rollback baseline has no active displays.");
        if (active.Count(entry => entry.Display.IsPrimary) != 1)
            diagnostics.Add("Rollback baseline must have exactly one primary display.");
        if (active.Any(entry => entry.Display.Resolution.Width == 0 || entry.Display.Resolution.Height == 0
            || entry.Display.RefreshRate.Numerator == 0 || entry.Display.RefreshRate.Denominator == 0
            || entry.Display.Orientation == DisplayOrientation.Unknown))
            diagnostics.Add("Rollback baseline contains an invalid display mode.");
        var observations = active.Select(entry => new DisplayObservation(entry.Display, entry.IdentityEvidence,
            entry.ConnectionEvidence)).ToArray();
        var matches = new DisplayIdentityMatcher().Reconcile(observations, known, _time.GetUtcNow());
        var ids = new List<DisplayIdentity>();
        for (var index = 0; index < active.Length; index++)
        {
            var resolution = matches.Resolutions[index];
            if (resolution.Id is not { } id || known.All(item => item.Id != id)
                || resolution.Result is not (IdentityResult.New or IdentityResult.Matched)
                || resolution.Confidence is not (IdentityConfidence.Strong or IdentityConfidence.Exact))
                diagnostics.Add($"Active rollback display '{active[index].Display.Name}' lacks a unique Strong or Exact persistent identity.");
            else ids.Add(id);
        }
        if (ids.Distinct().Count() != ids.Count) diagnostics.Add("Rollback baseline contains duplicate physical identities.");
        if (diagnostics.Count > 0) return new(null, diagnostics);
        var now = _time.GetUtcNow();
        var targets = active.Select((entry, index) => new DisplayProfileTarget(ids[index], true,
            entry.Display.IsPrimary, entry.Display.Position, entry.Display.Resolution, entry.Display.RefreshRate,
            entry.Display.Orientation)).ToArray();
        var profile = new DisplayProfile(Guid.NewGuid(), "Ephemeral rollback baseline", targets, now, now);
        var errors = DisplayProfileValidator.Validate(profile);
        return errors.Count == 0 ? new(profile, []) : new(null, errors);
    }

    private async Task<ProfileApplyResult> VerifyWithRetriesAsync(DisplayProfile profile,
        IReadOnlyList<KnownDisplay> known, string transactionId, string phase,
        CancellationToken cancellationToken)
    {
        ProfileApplyResult? last = null;
        for (var attempt = 1; attempt <= _verificationAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                _logger.LogDebug("PROFILE txn={TransactionId} {Phase} verification attempt {Attempt}/{AttemptLimit} started.",
                    transactionId, phase, attempt, _verificationAttempts);
                last = Verify(profile, known, await _verification.GetDisplaysAsync(cancellationToken));
                if (last.Status == ProfileApplyStatus.Applied)
                {
                    _logger.LogInformation("PROFILE txn={TransactionId} {Phase} verification attempt {Attempt} succeeded.",
                        transactionId, phase, attempt);
                    return last;
                }
                _logger.LogWarning("PROFILE txn={TransactionId} {Phase} verification attempt {Attempt} mismatched: {Diagnostics}",
                    transactionId, phase, attempt, string.Join(" | ", last.Diagnostics));
            }
            catch (DisplayDiscoveryException exception)
            {
                _logger.LogWarning(exception,
                    "PROFILE txn={TransactionId} {Phase} verification attempt {Attempt} could not discover displays.",
                    transactionId, phase, attempt);
                last = new(ProfileApplyStatus.PartiallyApplied,
                    [$"Post-apply discovery attempt {attempt} failed: {exception.Message}"]);
            }
            if (attempt < _verificationAttempts && _verificationDelay > TimeSpan.Zero)
                await Task.Delay(_verificationDelay, _time, cancellationToken);
        }
        return last ?? new(ProfileApplyStatus.PartiallyApplied, ["Post-apply verification produced no result."]);
    }

    private async Task<ProfileApplyResult> RecoverAsync(DisplayProfile baseline, IReadOnlyList<KnownDisplay> known,
        string transactionId, string requestedFailure, IReadOnlyList<string>? requestedDiagnostics = null)
    {
        using var recovery = new CancellationTokenSource(_recoveryTimeout);
        var diagnostics = new List<string>();
        if (requestedDiagnostics is not null) diagnostics.AddRange(requestedDiagnostics);
        _logger.LogWarning("RECOVERY txn={TransactionId} started: {Reason}", transactionId, requestedFailure);
        try
        {
            var preparation = Prepare(baseline, known, transactionId, recovery.Token);
            if (preparation.Configuration is null)
                return RecoveryFailed(requestedFailure, diagnostics.Concat(preparation.Diagnostics),
                    "Rollback could not resolve and construct the previous topology from fresh CCD routes.");
            var configuration = preparation.Configuration;
            _logger.LogDebug("RECOVERY txn={TransactionId} fresh CCD routes resolved; paths={PathCount}; modes={ModeCount}.",
                transactionId, configuration.Paths.Length, configuration.Modes.Length);
            _logger.LogDebug("CCD txn={TransactionId} rollback SDC_VALIDATE starting; flags=0x{Flags:X}.",
                transactionId, ValidationFlags);
            var result = _api.Set(configuration.Paths, configuration.Modes, ValidationFlags);
            if (result != 0)
            {
                _logger.LogError("CCD txn={TransactionId} rollback SDC_VALIDATE failed; returnCode={ReturnCode}.",
                    transactionId, result);
                return RecoveryFailed(requestedFailure, diagnostics,
                    $"Rollback SetDisplayConfig validation failed: {Message(result)}");
            }
            _logger.LogInformation("CCD txn={TransactionId} rollback SDC_VALIDATE succeeded; returnCode={ReturnCode}.",
                transactionId, result);
            recovery.Token.ThrowIfCancellationRequested();
            try
            {
                _logger.LogInformation("CCD txn={TransactionId} rollback SDC_APPLY starting; flags=0x{Flags:X}.",
                    transactionId, ApplyFlags);
                result = _api.Set(configuration.Paths, configuration.Modes, ApplyFlags);
                if (result != 0)
                {
                    _logger.LogWarning("CCD txn={TransactionId} rollback SDC_APPLY returned uncertain error {ReturnCode}.",
                        transactionId, result);
                    diagnostics.Add($"Rollback SetDisplayConfig apply reported an uncertain failure: {Message(result)}");
                }
                else
                    _logger.LogInformation("CCD txn={TransactionId} rollback SDC_APPLY succeeded; returnCode={ReturnCode}.",
                        transactionId, result);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "CCD txn={TransactionId} rollback SDC_APPLY threw an uncertain failure.",
                    transactionId);
                diagnostics.Add(
                    $"Rollback SetDisplayConfig apply threw an uncertain failure ({exception.GetType().Name}): {exception.Message}");
            }
            var verified = await VerifyWithRetriesAsync(baseline, known, transactionId, "rollback", recovery.Token);
            if (verified.Status != ProfileApplyStatus.Applied)
                return RecoveryFailed(requestedFailure, diagnostics.Concat(verified.Diagnostics),
                    "Rollback apply was attempted, but the previous topology could not be verified.");
            return new(ProfileApplyStatus.RolledBack,
                Summary(requestedFailure, true, true, true, "Previous topology restored and verified.")
                    .Concat(diagnostics).Concat(verified.Diagnostics).ToArray(),
                NativeMutationAttempted: true, RollbackAttempted: true, RollbackSucceeded: true,
                FinalTopologyVerified: true);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "RECOVERY txn={TransactionId} failed before the baseline could be verified.",
                transactionId);
            return RecoveryFailed(requestedFailure, diagnostics,
                $"Rollback failed with {exception.GetType().Name}: {exception.Message}");
        }
    }

    private static ProfileApplyResult RecoveryFailed(string requestedFailure, IEnumerable<string> diagnostics,
        string rollbackFailure) => new(ProfileApplyStatus.RollbackFailed,
        Summary(requestedFailure, true, true, false, "Final topology is uncertain; previous topology was not proven restored.")
            .Concat(diagnostics).Append(rollbackFailure).ToArray(),
        NativeMutationAttempted: true, RollbackAttempted: true, FinalTopologyVerified: false);

    private static ProfileApplyResult BeforeMutation(ProfileApplyStatus status, string outcome,
        IEnumerable<string> diagnostics) => new(status,
        Summary(outcome, false, false, false, "No native mutation was attempted by DisplayCore.")
            .Concat(diagnostics).ToArray());

    private static IReadOnlyList<string> Summary(string outcome, bool mutation, bool rollback,
        bool rollbackSucceeded, string final) =>
    [
        "Requested profile outcome: " + outcome,
        $"Native mutation attempted: {(mutation ? "yes" : "no")}.",
        $"Rollback attempted: {(rollback ? "yes" : "no")}.",
        "Rollback succeeded: " + (rollback ? rollbackSucceeded ? "yes." : "no." : "not applicable."),
        "Final verified topology status: " + final
    ];

    private ProfileApplyResult Verify(DisplayProfile profile, IReadOnlyList<KnownDisplay> known, DisplaySnapshot actual)
    {
        var active = actual.Displays.Where(entry => entry.Display.IsActive).ToArray();
        var observations = active.Select(entry => new DisplayObservation(entry.Display, entry.IdentityEvidence, entry.ConnectionEvidence)).ToArray();
        var matches = new DisplayIdentityMatcher().Reconcile(observations, known, _time.GetUtcNow());
        var resolved = active.Select((entry, index) => (entry, resolution: matches.Resolutions[index]))
            .Where(item => item.resolution.Id.HasValue && item.resolution.Confidence is IdentityConfidence.Strong or IdentityConfidence.Exact)
            .ToArray();
        var diagnostics = new List<string>();
        var expected = profile.Displays.Where(target => target.Enabled).ToArray();
        if (active.Length == 0) diagnostics.Add("Windows reported no active displays.");
        if (active.Count(entry => entry.Display.IsPrimary) != 1)
            diagnostics.Add($"Windows reported {active.Count(entry => entry.Display.IsPrimary)} primary displays; exactly one is required.");
        if (active.Any(entry => entry.Display.Resolution.Width == 0 || entry.Display.Resolution.Height == 0
            || entry.Display.RefreshRate.Numerator == 0 || entry.Display.RefreshRate.Denominator == 0
            || entry.Display.Orientation == DisplayOrientation.Unknown))
            diagnostics.Add("Windows reported an active display with an invalid zero mode.");
        if (resolved.Select(item => item.resolution.Id).Distinct().Count() != resolved.Length)
            diagnostics.Add("Windows reported duplicate resolved physical display identities.");
        if (resolved.Length != active.Length)
            diagnostics.Add($"Only {resolved.Length} of {active.Length} active displays resolved to a unique Strong or Exact identity.");
        if (active.Length != expected.Length)
            diagnostics.Add($"Expected {expected.Length} active displays but Windows reported {active.Length}.");

        var observedTargets = resolved.Select(item => new DisplayProfileTarget(
            item.resolution.Id!.Value,
            true,
            item.entry.Display.IsPrimary,
            item.entry.Display.Position,
            item.entry.Display.Resolution,
            item.entry.Display.RefreshRate,
            item.entry.Display.Orientation)).ToArray();
        var requestedTopology = DisplayProfileTopology.Create(profile.Displays);
        var observedTopology = DisplayProfileTopology.Create(observedTargets);
        var difference = requestedTopology.DifferenceFrom(observedTopology);
        if (difference is not null)
        {
            diagnostics.Add("Topology verification mismatch: " + difference + ".");
            diagnostics.Add("Requested raw topology: " + DisplayProfileTopology.FormatRaw(profile.Displays));
            diagnostics.Add("Observed raw topology: " + DisplayProfileTopology.FormatRaw(observedTargets));
            diagnostics.Add("Requested canonical topology: " + requestedTopology);
            diagnostics.Add("Observed canonical topology: " + observedTopology);
        }
        else if (!string.Equals(DisplayProfileTopology.FormatRaw(profile.Displays),
                     DisplayProfileTopology.FormatRaw(observedTargets), StringComparison.Ordinal))
            diagnostics.Add("Raw coordinates differ only by canonical translation or excluded-display compaction; canonical topology is equivalent.");
        return diagnostics.Count == 0
            ? new(ProfileApplyStatus.Applied, ["SetDisplayConfig applied and the identity-resolved active topology matches the profile."])
            : difference is null && diagnostics.All(item => item.StartsWith("Raw coordinates differ", StringComparison.Ordinal))
                ? new(ProfileApplyStatus.Applied, diagnostics)
                : new(ProfileApplyStatus.PartiallyApplied, diagnostics);
    }

    private static bool TrySelectRoutes(IReadOnlyList<(DisplayProfileTarget Target, CcdProfileEndpoint Endpoint)> selected,
        out CcdNative.PathInfo[] routes, out string error)
    {
        var chosen = new CcdNative.PathInfo[selected.Count];
        var usedSources = new HashSet<string>(StringComparer.Ordinal);
        bool Search(int index)
        {
            if (index == selected.Count) return true;
            foreach (var route in selected[index].Endpoint.Routes
                .Where(path => (path.Flags & CcdNative.PathActive) != 0 || path.Target.Available != 0)
                .OrderByDescending(path => (path.Flags & CcdNative.PathActive) != 0))
            {
                var source = route.Source.Adapter + ":" + route.Source.Id;
                if (!usedSources.Add(source)) continue;
                chosen[index] = route;
                if (Search(index + 1)) return true;
                usedSources.Remove(source);
            }
            return false;
        }
        if (!Search(0))
        {
            routes = [];
            error = "No collision-free CCD source route exists for all enabled physical displays.";
            return false;
        }
        routes = chosen;
        error = "";
        return true;
    }

    private static (CcdNative.PathInfo[] Paths, CcdNative.ModeInfo[] Modes) BuildConfiguration(
        IReadOnlyList<(DisplayProfileTarget Target, CcdProfileEndpoint Endpoint)> selected, CcdNative.PathInfo[] routes)
    {
        var paths = new CcdNative.PathInfo[routes.Length];
        var modes = new CcdNative.ModeInfo[routes.Length];
        for (var index = 0; index < routes.Length; index++)
        {
            var target = selected[index].Target;
            var path = routes[index];
            path.Flags = CcdNative.PathActive | (path.Flags & CcdNative.PathSupportVirtualMode);
            // Virtual-aware bitfields are cloneGroupId in the low word and sourceModeInfoIdx in the high word.
            path.Source.ModeIndex = (path.Flags & CcdNative.PathSupportVirtualMode) != 0
                ? (uint)index << 16 | 0xffffu : (uint)index;
            path.Target.ModeIndex = uint.MaxValue;
            path.Target.RefreshRate = new() { Numerator = target.RefreshRate.Numerator, Denominator = target.RefreshRate.Denominator };
            path.Target.Rotation = Rotation(target.Orientation);
            // QDC_ALL_PATHS reports UNSPECIFIED for inactive targets. SetDisplayConfig rejects that value
            // when a refresh rate is supplied, so request the progressive mode represented by the profile.
            path.Target.ScanLineOrdering = 1;
            paths[index] = path;
            var portrait = target.Orientation is DisplayOrientation.Portrait or DisplayOrientation.PortraitFlipped;
            modes[index] = new()
            {
                Type = 1, Id = path.Source.Id, Adapter = path.Source.Adapter,
                // CCD source surfaces are unrotated; portrait orientation is carried by the target path.
                Source = new() { Width = portrait ? target.Resolution.Height : target.Resolution.Width,
                    Height = portrait ? target.Resolution.Width : target.Resolution.Height,
                    PixelFormat = 4, X = target.Position.X, Y = target.Position.Y }
            };
        }
        return (paths, modes);
    }

    private static IReadOnlyList<string> ValidateConfiguration(CcdNative.PathInfo[] paths, CcdNative.ModeInfo[] modes)
    {
        var errors = new List<string>();
        var references = new HashSet<int>();
        var pathSources = new HashSet<(CcdNative.Luid Adapter, uint Id)>();
        var modeKeys = new HashSet<(uint Type, CcdNative.Luid Adapter, uint Id)>();
        for (var pathIndex = 0; pathIndex < paths.Length; pathIndex++)
        {
            var path = paths[pathIndex];
            var virtualMode = (path.Flags & CcdNative.PathSupportVirtualMode) != 0;
            if ((path.Flags & CcdNative.PathActive) == 0)
                errors.Add($"CCD path {pathIndex} is not active.");
            if ((path.Flags & ~(CcdNative.PathActive | CcdNative.PathSupportVirtualMode)) != 0)
                errors.Add($"CCD path {pathIndex} contains unsupported flags 0x{path.Flags:X8}.");
            if (!pathSources.Add((path.Source.Adapter, path.Source.Id)))
                errors.Add($"CCD path {pathIndex} reuses source {path.Source.Adapter}:{path.Source.Id}.");
            if (path.Target.RefreshRate.Numerator != 0 && path.Target.RefreshRate.Denominator != 0
                && path.Target.ScanLineOrdering is < 1 or > 3)
                errors.Add($"CCD path {pathIndex} has no valid scan-line ordering for its supplied refresh rate.");

            var sourceIndex = virtualMode ? path.Source.ModeIndex >> 16 : path.Source.ModeIndex;
            var sourceInvalid = sourceIndex == (virtualMode ? 0xffffu : uint.MaxValue);
            if (virtualMode && (path.Source.ModeIndex & 0xffffu) != 0xffffu)
                errors.Add($"CCD path {pathIndex} has a clone group despite supplying a source mode.");
            ValidateReference(pathIndex, sourceIndex, sourceInvalid, 1, path.Source.Adapter, path.Source.Id, "source");

            var targetIndex = virtualMode ? path.Target.ModeIndex >> 16 : path.Target.ModeIndex;
            ValidateReference(pathIndex, targetIndex, targetIndex == (virtualMode ? 0xffffu : uint.MaxValue),
                2, path.Target.Adapter, path.Target.Id, "target");
            if (virtualMode)
            {
                var desktopIndex = path.Target.ModeIndex & 0xffffu;
                ValidateReference(pathIndex, desktopIndex, desktopIndex == 0xffffu,
                    3, path.Target.Adapter, path.Target.Id, "desktop-image");
            }
        }
        for (var modeIndex = 0; modeIndex < modes.Length; modeIndex++)
        {
            var mode = modes[modeIndex];
            if (!modeKeys.Add((mode.Type, mode.Adapter, mode.Id)))
                errors.Add($"CCD mode {modeIndex} duplicates type/adapter/id {mode.Type}:{mode.Adapter}:{mode.Id}.");
            if (!references.Contains(modeIndex)) errors.Add($"CCD mode {modeIndex} is not referenced by a path.");
        }
        return errors;

        void ValidateReference(int pathIndex, uint modeIndex, bool invalid, uint expectedType,
            CcdNative.Luid adapter, uint id, string label)
        {
            if (invalid) return;
            if (modeIndex >= modes.Length)
            {
                errors.Add($"CCD path {pathIndex} has an out-of-range {label} mode index {modeIndex}.");
                return;
            }
            references.Add((int)modeIndex);
            var mode = modes[modeIndex];
            if (mode.Type != expectedType || !mode.Adapter.Equals(adapter) || mode.Id != id)
                errors.Add($"CCD path {pathIndex} has a mismatched {label} mode reference.");
        }
    }

    private static uint Rotation(DisplayOrientation orientation) => orientation switch
    {
        DisplayOrientation.Landscape => 1,
        DisplayOrientation.Portrait => 2,
        DisplayOrientation.LandscapeFlipped => 3,
        DisplayOrientation.PortraitFlipped => 4,
        _ => throw new DisplayProfileException("Unsupported display orientation.")
    };

    private static bool Equivalent(RefreshRate left, RefreshRate right) =>
        left.Numerator != 0 && left.Denominator != 0 && right.Numerator != 0 && right.Denominator != 0
        && (ulong)left.Numerator * right.Denominator == (ulong)right.Numerator * left.Denominator;
    private static string Message(int error) => $"{new Win32Exception(error).Message} (Windows error {error}).";
}

internal sealed class NativeCcdProfileApi : ICcdProfileApi
{
    public CcdProfileTopology Read(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = CcdNative.GetDisplayConfigBufferSizes(CcdNative.QueryAllFlags, out var pathCount, out var modeCount);
            if (result == CcdNative.InsufficientBuffer) continue;
            Check(result, "GetDisplayConfigBufferSizes(QDC_ALL_PATHS)");
            var paths = new CcdNative.PathInfo[pathCount];
            var modes = new CcdNative.ModeInfo[modeCount];
            result = CcdNative.QueryDisplayConfig(CcdNative.QueryAllFlags, ref pathCount, paths, ref modeCount, modes, 0);
            if (result == CcdNative.InsufficientBuffer) continue;
            Check(result, "QueryDisplayConfig(QDC_ALL_PATHS)");
            Array.Resize(ref paths, checked((int)pathCount));
            var endpoints = new List<CcdProfileEndpoint>();
            foreach (var group in paths.GroupBy(path => path.Target.Adapter + ":" + path.Target.Id))
            {
                if (!group.Any(path => (path.Flags & 1) != 0 || path.Target.Available != 0)) continue;
                var route = group.First();
                var target = new CcdNative.TargetName
                {
                    Header = CcdNative.CreateHeader<CcdNative.TargetName>(2, route.Target.Adapter, route.Target.Id)
                };
                if (CcdNative.GetTargetName(ref target) != 0 || string.IsNullOrWhiteSpace(target.DevicePath)) continue;
                var connection = DisplayMapper.Connection(route.Target.Technology);
                var identity = WindowsIdentityEvidenceReader.Read(target.DevicePath, connection == DisplayConnection.Internal);
                var display = new DetectedDisplay(endpoints.Count + 1,
                    string.IsNullOrWhiteSpace(target.FriendlyName) ? target.DevicePath : target.FriendlyName.Trim(),
                    target.DevicePath, (route.Flags & 1) != 0, false, new(1, 1), new(1, 1), new(0, 0),
                    DisplayMapper.Orientation(route.Target.Rotation), connection, null, null);
                endpoints.Add(new(group.ToArray(), new(display, identity.Evidence,
                    new(connection, target.DevicePath, null, route.Target.Adapter.ToString(), null,
                        route.Source.Id, route.Target.Id, target.ConnectorInstance))));
            }
            return new(endpoints);
        }
        throw new DisplayDiscoveryException("Display topology kept changing while resolving all CCD targets.");
    }

    public int Set(CcdNative.PathInfo[] paths, CcdNative.ModeInfo[] modes, uint flags)
        => CcdNative.SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Length, modes, flags);

    private static void Check(int result, string operation)
    {
        if (result != 0) throw new DisplayDiscoveryException($"{operation} failed: {new Win32Exception(result).Message} (Windows error {result}).");
    }
}
