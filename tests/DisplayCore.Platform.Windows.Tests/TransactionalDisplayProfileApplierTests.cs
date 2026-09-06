using DisplayCore.Application.Displays;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;
using DisplayCore.Platform.Windows.Displays;
using DisplayCore.Platform.Windows.Profiles;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class TransactionalDisplayProfileApplierTests
{
    private static readonly DisplayIdentity Identity = DisplayIdentity.Create();
    private static readonly DisplayIdentityEvidence Evidence = new()
        { Manufacturer = "DEL", Product = "TXN", SerialNumber = "ONE" };

    [TestMethod]
    public async Task Throwing_logger_cannot_prevent_requested_validation_apply_or_success_result()
    {
        var api = new Api([Topology(Endpoint(Evidence))]);
        var verification = new Verification(Baseline(), RequestedObservation());

        var result = await Applier(api, verification, logger: new ThrowingLogger<WindowsDisplayProfileApplier>())
            .ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(ProfileApplyStatus.Applied, result.Status);
        Assert.AreEqual(2, api.Calls.Count);
        Assert.IsTrue((api.Calls[0].Flags & CcdNative.Validate) != 0);
        Assert.IsTrue((api.Calls[1].Flags & CcdNative.Apply) != 0);
    }

    [TestMethod]
    public async Task Throwing_logger_cannot_interrupt_or_duplicate_verified_rollback()
    {
        var bad = Baseline() with { Display = Baseline().Display with { Resolution = new(1280, 720) } };
        var api = new Api([Topology(Endpoint(Evidence))]);
        var verification = new Verification(Baseline(), bad, bad, bad, Baseline());

        var result = await Applier(api, verification, logger: new ThrowingLogger<WindowsDisplayProfileApplier>())
            .ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        Assert.AreEqual(ProfileApplyStatus.RolledBack, result.Status);
        Assert.IsTrue(result.RollbackSucceeded);
        Assert.IsTrue(result.FinalTopologyVerified);
        Assert.AreEqual(4, api.Calls.Count,
            "Requested validate/apply and exactly one rollback validate/apply were expected.");
    }

    [TestMethod]
    public async Task Apply_return_failure_is_not_success_and_restores_verified_baseline()
    {
        var api = new Api([Topology(Endpoint(Evidence))], [0, 87, 0, 0]);
        var verification = new Verification(Baseline());

        var result = await Applier(api, verification).ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        Assert.AreEqual(ProfileApplyStatus.RolledBack, result.Status);
        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.NativeMutationAttempted);
        Assert.IsTrue(result.RollbackAttempted);
        Assert.IsTrue(result.RollbackSucceeded);
        Assert.IsTrue(result.FinalTopologyVerified);
        Assert.AreEqual(4, api.Calls.Count);
        AssertRollbackFlags(api);
    }

    [TestMethod]
    public async Task Post_apply_mismatch_retries_boundedly_then_rolls_back()
    {
        var bad = Baseline() with { Display = Baseline().Display with { Resolution = new(1280, 720) } };
        var verification = new Verification(Baseline(), bad, bad, bad, Baseline());
        var api = new Api([Topology(Endpoint(Evidence))]);

        var result = await Applier(api, verification).ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        Assert.AreEqual(ProfileApplyStatus.RolledBack, result.Status);
        Assert.AreEqual(5, verification.Calls);
        Assert.AreEqual(4, api.Calls.Count);
    }

    [TestMethod]
    public async Task Transaction_correlation_id_is_stable_through_apply_verification_rollback_and_final_outcome()
    {
        var bad = Baseline() with { Display = Baseline().Display with { Resolution = new(1280, 720) } };
        var verification = new Verification(Baseline(), bad, bad, bad, Baseline());
        var api = new Api([Topology(Endpoint(Evidence))]);
        var logger = new RecordingLogger<WindowsDisplayProfileApplier>();

        var result = await Applier(api, verification, logger: logger)
            .ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        Assert.AreEqual(ProfileApplyStatus.RolledBack, result.Status);
        var transactionIds = logger.Entries.Select(entry => entry.Properties.GetValueOrDefault("TransactionId"))
            .Where(value => value is not null).Distinct().ToArray();
        Assert.AreEqual(1, transactionIds.Length);
        var messages = string.Join(Environment.NewLine, logger.Entries.Select(entry => entry.Message));
        StringAssert.Contains(messages, "requested");
        StringAssert.Contains(messages, "verification attempt");
        StringAssert.Contains(messages, "RECOVERY");
        StringAssert.Contains(messages, "outcome=RolledBack");
    }

    [TestMethod]
    public async Task Rollback_reconstructs_exact_baseline_from_fresh_current_routes()
    {
        var secondId = DisplayIdentity.Create();
        var secondEvidence = new DisplayIdentityEvidence
            { Manufacturer = "SAM", Product = "TXN", SerialNumber = "TWO" };
        var primary = Entry(Evidence, true, new(0, 0), new(1920, 1080), new(60, 1), DisplayOrientation.Landscape);
        var portrait = Entry(secondEvidence, false, new(-1200, 0), new(1200, 1920), new(75, 1), DisplayOrientation.PortraitFlipped);
        var bad = primary with { Display = primary.Display with { Resolution = new(1280, 720) } };
        var initial = Topology(Endpoint(Evidence, 1, 7, 0), Endpoint(secondEvidence, 2, 7, 1));
        var fresh = Topology(Endpoint(Evidence, 10, 99, 5), Endpoint(secondEvidence, 20, 99, 6));
        var api = new Api([initial, fresh]);
        var verification = new Verification(new DisplayEntry[] { primary, portrait }, new DisplayEntry[] { bad },
            new DisplayEntry[] { bad }, new DisplayEntry[] { bad }, new DisplayEntry[] { primary, portrait });

        var result = await Applier(api, verification).ApplyAsync(Requested(),
            [Known(Identity, Evidence), Known(secondId, secondEvidence)]);

        Assert.AreEqual(ProfileApplyStatus.RolledBack, result.Status);
        var rollback = api.Calls[2];
        CollectionAssert.AreEquivalent(new uint[] { 10, 20 }, rollback.Paths.Select(path => path.Target.Id).ToArray());
        CollectionAssert.AreEquivalent(new uint[] { 5, 6 }, rollback.Paths.Select(path => path.Source.Id).ToArray());
        Assert.AreEqual(2, rollback.Paths.Length);
        Assert.AreEqual(0, rollback.Modes[0].Source.X);
        Assert.AreEqual(-1200, rollback.Modes[1].Source.X);
        Assert.AreEqual(1920u, rollback.Modes[1].Source.Width);
        Assert.AreEqual(1200u, rollback.Modes[1].Source.Height);
        Assert.AreEqual(75u, rollback.Paths[1].Target.RefreshRate.Numerator);
        Assert.AreEqual(1u, rollback.Paths[1].Target.RefreshRate.Denominator);
        Assert.AreEqual(4u, rollback.Paths[1].Target.Rotation);
        Assert.AreEqual(0, typeof(DisplayProfileTarget).GetProperties().Count(property =>
            property.Name.Contains("Adapter") || property.Name.Contains("Source") || property.Name.Contains("Target")
            || property.Name.Contains("ModeIndex") || property.Name.Contains("Enumeration")));
    }

    [TestMethod]
    public async Task Unexpected_exception_after_mutation_attempt_triggers_rollback()
    {
        var api = new Api([Topology(Endpoint(Evidence))],
            [0, new InvalidOperationException("injected after mutation boundary"), 0, 0]);

        var result = await Applier(api, new Verification(Baseline()))
            .ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        Assert.AreEqual(ProfileApplyStatus.RolledBack, result.Status);
        Assert.IsTrue(result.Diagnostics.Any(item => item.Contains("InvalidOperationException")));
        Assert.AreEqual(4, api.Calls.Count);
    }

    [TestMethod]
    public async Task Cancellation_before_mutation_propagates_without_rollback()
    {
        using var cancellation = new CancellationTokenSource();
        var api = new Api([Topology(Endpoint(Evidence))])
            { AfterSet = count => { if (count == 1) cancellation.Cancel(); } };

        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => Applier(api, new Verification(Baseline()))
            .ApplyAsync(Requested(), [Known(Identity, Evidence)], cancellation.Token));

        Assert.AreEqual(1, api.Calls.Count);
        Assert.IsTrue((api.Calls.Single().Flags & CcdNative.Validate) != 0);
    }

    [TestMethod]
    public async Task Cancellation_after_mutation_uses_independent_bounded_rollback_token()
    {
        using var cancellation = new CancellationTokenSource();
        var api = new Api([Topology(Endpoint(Evidence))])
            { AfterSet = count => { if (count == 2) cancellation.Cancel(); } };

        var result = await Applier(api, new Verification(Baseline()))
            .ApplyAsync(Requested(), [Known(Identity, Evidence)], cancellation.Token);

        Assert.AreEqual(ProfileApplyStatus.RolledBack, result.Status);
        Assert.IsTrue(result.Diagnostics.Any(item => item.Contains("cancellation")));
        Assert.AreEqual(4, api.Calls.Count);
    }

    [TestMethod]
    public async Task Rollback_validation_failure_is_reported_with_uncertain_final_state()
    {
        var api = new Api([Topology(Endpoint(Evidence))], [0, 0, 87]);
        var result = await Applier(api, AlwaysBadVerification()).ApplyAsync(Requested(), [Known(Identity, Evidence)]);
        AssertRollbackFailed(result, "validation failed");
        Assert.AreEqual(3, api.Calls.Count);
    }

    [TestMethod]
    public async Task Rollback_apply_failure_with_verified_baseline_is_reported_as_rolled_back()
    {
        var api = new Api([Topology(Endpoint(Evidence))], [0, 0, 0, 87]);
        var bad = Baseline() with { Display = Baseline().Display with { Resolution = new(1280, 720) } };
        var result = await Applier(api, new Verification(Baseline(), bad, bad, bad, Baseline()))
            .ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        Assert.AreEqual(ProfileApplyStatus.RolledBack, result.Status);
        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.RollbackSucceeded);
        Assert.IsTrue(result.FinalTopologyVerified);
        Assert.IsTrue(result.Diagnostics.Any(item => item.Contains("uncertain failure", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(4, api.Calls.Count);
        AssertRollbackFlags(api);
    }

    [TestMethod]
    public async Task Rollback_apply_failure_without_verified_baseline_is_rollback_failed()
    {
        var api = new Api([Topology(Endpoint(Evidence))], [0, 0, 0, 87]);
        var result = await Applier(api, AlwaysBadVerification()).ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        AssertRollbackFailed(result, "uncertain failure");
        Assert.IsTrue(result.Diagnostics.Any(item => item.Contains("could not be verified", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(4, api.Calls.Count);
    }

    [TestMethod]
    public async Task Rollback_apply_exception_with_verified_baseline_is_reported_as_rolled_back()
    {
        var api = new Api([Topology(Endpoint(Evidence))],
            [0, 0, 0, new InvalidOperationException("rollback apply fixture")]);
        var bad = Baseline() with { Display = Baseline().Display with { Resolution = new(1280, 720) } };
        var result = await Applier(api, new Verification(Baseline(), bad, bad, bad, Baseline()))
            .ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        Assert.AreEqual(ProfileApplyStatus.RolledBack, result.Status);
        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.RollbackSucceeded);
        Assert.IsTrue(result.FinalTopologyVerified);
        Assert.IsTrue(result.Diagnostics.Any(item => item.Contains("rollback apply fixture")));
        Assert.AreEqual(4, api.Calls.Count);
    }

    [TestMethod]
    public async Task Rollback_apply_exception_without_verified_baseline_is_rollback_failed()
    {
        var api = new Api([Topology(Endpoint(Evidence))],
            [0, 0, 0, new InvalidOperationException("rollback apply fixture")]);
        var result = await Applier(api, AlwaysBadVerification()).ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        AssertRollbackFailed(result, "rollback apply fixture");
        Assert.IsTrue(result.Diagnostics.Any(item => item.Contains("could not be verified", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(4, api.Calls.Count);
    }

    [TestMethod]
    public async Task Rollback_post_verification_failure_is_reported_and_stops_deterministically()
    {
        var verification = AlwaysBadVerification();
        var api = new Api([Topology(Endpoint(Evidence))]);

        var result = await Applier(api, verification).ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        AssertRollbackFailed(result, "could not be verified");
        Assert.AreEqual(7, verification.Calls);
        Assert.AreEqual(4, api.Calls.Count);
    }

    [TestMethod]
    public async Task Post_mutation_discovery_failures_retry_then_restore_verified_baseline()
    {
        var failure = new DisplayDiscoveryException("post-mutation discovery fixture");
        var verification = new Verification(Baseline(), failure, failure, failure, Baseline());
        var api = new Api([Topology(Endpoint(Evidence))]);

        var result = await Applier(api, verification).ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        Assert.AreEqual(ProfileApplyStatus.RolledBack, result.Status);
        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.RollbackSucceeded);
        Assert.IsTrue(result.FinalTopologyVerified);
        Assert.AreEqual(5, verification.Calls);
        Assert.AreEqual(4, api.Calls.Count);
        Assert.IsTrue(result.Diagnostics.Any(item => item.Contains("post-mutation discovery fixture")));
    }

    [TestMethod]
    public async Task Recovery_verification_timeout_expires_and_stops_without_an_unbounded_loop()
    {
        var api = new Api([Topology(Endpoint(Evidence))]);
        var verification = new RecoveryTimeoutVerification();

        var result = await Applier(api, verification, TimeSpan.FromMilliseconds(50))
            .ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        AssertRollbackFailed(result, "canceled");
        Assert.AreEqual(5, verification.Calls);
        Assert.AreEqual(4, api.Calls.Count);
    }

    [TestMethod]
    public async Task Unavailable_fresh_identity_route_prevents_unsafe_rollback_guess()
    {
        var bad = Baseline() with { Display = Baseline().Display with { Resolution = new(1280, 720) } };
        var api = new Api([Topology(Endpoint(Evidence)), Topology()]);
        var result = await Applier(api, new Verification(Baseline(), bad, bad, bad))
            .ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        AssertRollbackFailed(result, "fresh CCD routes");
        Assert.AreEqual(2, api.Calls.Count);
    }

    [TestMethod]
    public async Task Ambiguous_fresh_identity_routes_prevent_unsafe_rollback_guess()
    {
        var bad = Baseline() with { Display = Baseline().Display with { Resolution = new(1280, 720) } };
        var ambiguous = Topology(Endpoint(Evidence, 10, 99, 5), Endpoint(Evidence, 20, 99, 6));
        var api = new Api([Topology(Endpoint(Evidence)), ambiguous]);

        var result = await Applier(api, new Verification(Baseline(), bad, bad, bad))
            .ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        AssertRollbackFailed(result, "fresh CCD routes");
        Assert.AreEqual(2, api.Calls.Count);
    }

    [TestMethod]
    public async Task Unsafe_baseline_with_no_primary_fails_before_native_validation()
    {
        var unsafeBaseline = Baseline() with { Display = Baseline().Display with { IsPrimary = false } };
        var api = new Api([Topology(Endpoint(Evidence))]);

        var result = await Applier(api, new Verification(unsafeBaseline))
            .ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        Assert.AreEqual(ProfileApplyStatus.FailedBeforeMutation, result.Status);
        Assert.IsFalse(result.NativeMutationAttempted);
        Assert.AreEqual(0, api.Calls.Count);
    }

    [TestMethod]
    public async Task Unresolved_baseline_identity_prevents_unattended_mutation()
    {
        var unknownEvidence = new DisplayIdentityEvidence
            { Manufacturer = "OTHER", Product = "UNKNOWN", SerialNumber = "NOT-REGISTERED" };
        var api = new Api([Topology(Endpoint(Evidence))]);

        var result = await Applier(api, new Verification(Entry(unknownEvidence, true, new(0, 0),
                new(1920, 1080), new(60, 1), DisplayOrientation.Landscape)))
            .ApplyAsync(Requested(), [Known(Identity, Evidence)]);

        Assert.AreEqual(ProfileApplyStatus.FailedBeforeMutation, result.Status);
        Assert.IsTrue(result.Diagnostics.Any(item => item.Contains("persistent identity")));
        Assert.AreEqual(0, api.Calls.Count);
    }

    private static WindowsDisplayProfileApplier Applier(Api api, IDisplayProvider verification,
        TimeSpan? recoveryTimeout = null, ILogger<WindowsDisplayProfileApplier>? logger = null) =>
        new(api, verification, TimeProvider.System, 3, TimeSpan.Zero,
            recoveryTimeout ?? TimeSpan.FromSeconds(2), logger);

    private static DisplayProfile Requested()
    {
        var now = DateTimeOffset.UtcNow;
        return new(Guid.NewGuid(), "Requested", [new(Identity, true, true, new(0, 0), new(1080, 1920),
            new(60000, 1000), DisplayOrientation.PortraitFlipped)], now, now);
    }

    private static DisplayEntry Baseline() => Entry(Evidence, true, new(0, 0), new(1920, 1080),
        new(60, 1), DisplayOrientation.Landscape);

    private static DisplayEntry RequestedObservation() => Entry(Evidence, true, new(0, 0), new(1080, 1920),
        new(60000, 1000), DisplayOrientation.PortraitFlipped);

    private static DisplayEntry Entry(DisplayIdentityEvidence evidence, bool primary, DesktopPosition position,
        DisplayResolution resolution, RefreshRate refresh, DisplayOrientation orientation)
    {
        var display = new DetectedDisplay(primary ? 1 : 2, evidence.SerialNumber ?? "Display", "transient", true,
            primary, resolution, refresh, position, orientation, DisplayConnection.DisplayPort,
            evidence.Manufacturer, evidence.Product);
        return new(display, []) { IdentityEvidence = evidence };
    }

    private static KnownDisplay Known(DisplayIdentity id, DisplayIdentityEvidence evidence) =>
        new(id, evidence.SerialNumber ?? "Display", evidence, IdentityConfidence.Exact,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null);

    private static CcdProfileEndpoint Endpoint(DisplayIdentityEvidence evidence, uint target = 1,
        uint adapter = 7, uint source = 0)
    {
        var path = new CcdNative.PathInfo
        {
            Source = new() { Adapter = new() { Low = adapter }, Id = source },
            Target = new() { Adapter = new() { Low = adapter }, Id = target, Available = 1 },
            Flags = CcdNative.PathActive | CcdNative.PathSupportVirtualMode
        };
        return new([path], new(Entry(evidence, target == 1, new(0, 0), new(1920, 1080),
            new(60, 1), DisplayOrientation.Landscape).Display, evidence, null));
    }

    private static CcdProfileTopology Topology(params CcdProfileEndpoint[] endpoints) => new(endpoints);

    private static Verification AlwaysBadVerification()
    {
        var bad = Baseline() with { Display = Baseline().Display with { Resolution = new(1280, 720) } };
        return new(Baseline(), bad);
    }

    private static void AssertRollbackFailed(ProfileApplyResult result, string diagnostic)
    {
        Assert.AreEqual(ProfileApplyStatus.RollbackFailed, result.Status);
        Assert.IsTrue(result.NativeMutationAttempted);
        Assert.IsTrue(result.RollbackAttempted);
        Assert.IsFalse(result.RollbackSucceeded);
        Assert.IsFalse(result.FinalTopologyVerified);
        Assert.IsTrue(result.Diagnostics.Any(item => item.Contains(diagnostic, StringComparison.OrdinalIgnoreCase)));
    }

    private static void AssertRollbackFlags(Api api)
    {
        var validation = api.Calls[2].Flags;
        var apply = api.Calls[3].Flags;
        Assert.IsTrue((validation & CcdNative.Validate) != 0);
        Assert.IsFalse((validation & CcdNative.Apply) != 0);
        Assert.IsTrue((validation & CcdNative.UseSupplied) != 0);
        Assert.IsTrue((validation & CcdNative.VirtualModeAware) != 0);
        Assert.IsFalse((validation & CcdNative.AllowChanges) != 0);
        Assert.IsFalse((validation & CcdNative.SaveToDatabase) != 0);
        Assert.IsTrue((apply & CcdNative.Apply) != 0);
        Assert.IsFalse((apply & CcdNative.Validate) != 0);
        Assert.IsTrue((apply & CcdNative.UseSupplied) != 0);
        Assert.IsTrue((apply & CcdNative.VirtualModeAware) != 0);
        Assert.IsTrue((apply & CcdNative.SaveToDatabase) != 0);
        Assert.IsFalse((apply & CcdNative.AllowChanges) != 0);
    }

    private sealed class Api(IEnumerable<CcdProfileTopology> topologies, IEnumerable<object>? outcomes = null) : ICcdProfileApi
    {
        private readonly Queue<CcdProfileTopology> _topologies = new(topologies);
        private readonly Queue<object> _outcomes = new(outcomes ?? []);
        public Action<int>? AfterSet { get; init; }
        public List<(CcdNative.PathInfo[] Paths, CcdNative.ModeInfo[] Modes, uint Flags)> Calls { get; } = [];

        public CcdProfileTopology Read(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return _topologies.Count > 1 ? _topologies.Dequeue() : _topologies.Peek();
        }

        public int Set(CcdNative.PathInfo[] paths, CcdNative.ModeInfo[] modes, uint flags)
        {
            Calls.Add((paths, modes, flags));
            var outcome = _outcomes.Count == 0 ? 0 : _outcomes.Dequeue();
            AfterSet?.Invoke(Calls.Count);
            if (outcome is Exception exception) throw exception;
            return (int)outcome;
        }
    }

    private sealed class Verification(params object[] observations) : IDisplayProvider
    {
        private readonly Queue<object> _observations = new(observations);
        public int Calls { get; private set; }

        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            cancellationToken.ThrowIfCancellationRequested();
            var observation = _observations.Count > 1 ? _observations.Dequeue() : _observations.Peek();
            if (observation is Exception exception) return Task.FromException<DisplaySnapshot>(exception);
            var entries = observation is DisplayEntry entry ? new[] { entry } : (DisplayEntry[])observation;
            return Task.FromResult(new DisplaySnapshot(DateTimeOffset.UtcNow, entries, []));
        }
    }

    private sealed class RecoveryTimeoutVerification : IDisplayProvider
    {
        public int Calls { get; private set; }

        public async Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Calls == 1)
                return new DisplaySnapshot(DateTimeOffset.UtcNow, [Baseline()], []);
            if (Calls <= 4)
            {
                var bad = Baseline() with { Display = Baseline().Display with { Resolution = new(1280, 720) } };
                return new DisplaySnapshot(DateTimeOffset.UtcNow, [bad], []);
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new AssertFailedException("Recovery verification did not observe its bounded cancellation token.");
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(string Message, Dictionary<string, object?> Properties)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => Scope.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var properties = state is IEnumerable<KeyValuePair<string, object?>> values
                ? values.ToDictionary(pair => pair.Key, pair => pair.Value)
                : [];
            Entries.Add((formatter(state, exception), properties));
        }

        private sealed class Scope : IDisposable
        {
            public static readonly Scope Instance = new();
            public void Dispose() { }
        }
    }

    private sealed class ThrowingLogger<T> : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull =>
            throw new InvalidOperationException("BeginScope logging fixture");
        public bool IsEnabled(LogLevel logLevel) => throw new InvalidOperationException("IsEnabled logging fixture");
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => throw new InvalidOperationException("Log logging fixture");
    }
}
