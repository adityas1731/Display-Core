using DisplayCore.Application.Displays;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class DisplayProfileServiceTests
{
    private static readonly DisplayIdentity Identity = DisplayIdentity.Create();

    [TestMethod]
    public async Task Capture_uses_physical_identity_and_rejects_equivalent_topology()
    {
        var store = new Store();
        var service = new DisplayProfileService(new Displays(), store, new Applier(), new Transitions());
        var first = await service.CaptureAsync(" Main ");
        var duplicate = await Assert.ThrowsExceptionAsync<DuplicateDisplayProfileException>(() =>
            service.CaptureAsync("main"));

        Assert.AreEqual(first.Id, duplicate.ExistingProfile.Id);
        Assert.AreEqual("Main", duplicate.ExistingProfile.Name);
        Assert.AreEqual(1, store.Items.Length);
        var target = first.Displays.Single();
        Assert.AreEqual(Identity, target.DisplayId);
        Assert.IsNull(typeof(DisplayProfileTarget).GetProperty("EnumerationId"));
        Assert.AreEqual(new DesktopPosition(0, 0), target.Position);
        Assert.AreEqual(DisplayOrientation.PortraitFlipped, target.Orientation);
        Assert.AreEqual(1, store.SaveCalls);
    }

    [TestMethod]
    public async Task Capture_succeeds_for_correlated_serialless_internal_panel_composite()
    {
        var registry = new RegistryStore();
        var displays = new IdentityDisplayProvider(new InternalPanelDisplays(), registry);
        var profiles = new Store();
        var service = new DisplayProfileService(displays, profiles, new Applier(), new Transitions());

        var profile = await service.CaptureAsync("Laptop");

        Assert.AreEqual(1, profile.Displays.Count);
        Assert.AreEqual(registry.Items.Single().Id, profile.Displays.Single().DisplayId);
        Assert.AreEqual(IdentityConfidence.Strong, registry.Items.Single().Confidence);
        Assert.AreEqual(1, profiles.SaveCalls);
    }

    [TestMethod]
    public async Task Different_name_with_same_topology_is_rejected_without_persisting()
    {
        var store = new Store();
        var service = new DisplayProfileService(new Displays(), store, new Applier(), new Transitions());
        var existing = await service.CaptureAsync("Main");

        var duplicate = await Assert.ThrowsExceptionAsync<DuplicateDisplayProfileException>(() =>
            service.CaptureAsync("Same layout"));

        Assert.AreEqual(existing.Id, duplicate.ExistingProfile.Id);
        Assert.AreEqual("Main", duplicate.ExistingProfile.Name);
        Assert.AreEqual(1, store.SaveCalls);
        Assert.AreEqual(1, store.Items.Length);
    }

    [TestMethod]
    public async Task Different_effective_topology_is_allowed_and_historical_duplicates_still_load()
    {
        var now = DateTimeOffset.UtcNow;
        var historical = new DisplayProfile(Guid.NewGuid(), "Historical", [new(Identity, true, true,
            new(0, 0), new(1080, 1920), new(60, 1), DisplayOrientation.Landscape)], now, now);
        var duplicate = historical with { Id = Guid.NewGuid(), Name = "Historical duplicate" };
        var store = new Store { Items = [historical, duplicate] };
        var service = new DisplayProfileService(new Displays(), store, new Applier(), new Transitions());

        Assert.AreEqual(2, (await service.ListAsync()).Count);
        var captured = await service.CaptureAsync("Portrait");

        Assert.AreEqual(DisplayOrientation.PortraitFlipped, captured.Displays.Single().Orientation);
        Assert.AreEqual(3, store.Items.Length);
    }

    [TestMethod]
    public async Task List_and_delete_are_persistent_crud_operations()
    {
        var store = new Store();
        var service = new DisplayProfileService(new Displays(), store, new Applier(), new Transitions());
        var profile = await service.CaptureAsync("Zed");
        store.Items = [profile, profile with { Id = Guid.NewGuid(), Name = "Alpha",
            Displays = [profile.Displays.Single() with { Orientation = DisplayOrientation.Landscape }] }];
        CollectionAssert.AreEqual(new[] { "Alpha", "Zed" }, (await service.ListAsync()).Select(item => item.Name).ToArray());
        await service.DeleteAsync(profile.Id);
        Assert.AreEqual("Alpha", (await service.ListAsync()).Single().Name);
    }

    [TestMethod]
    public async Task Delete_reports_and_removes_dependent_profile_hotkeys()
    {
        var store = new Store(); var dependencies = new Dependencies { Count = 3 };
        var service = new DisplayProfileService(new Displays(), store, new Applier(), new Transitions(),
            hotkeyDependencies: dependencies);
        var profile = await service.CaptureAsync("Main");

        var impact = await service.GetDeleteImpactAsync(profile.Id);
        await service.DeleteAsync(profile.Id);

        Assert.AreEqual(3, impact.DependentHotkeyCount);
        Assert.AreEqual(profile.Id, dependencies.Removed);
        Assert.AreEqual(0, store.Items.Length);
    }

    [TestMethod]
    public async Task Apply_resolves_known_identity_and_brackets_wallpaper_transition()
    {
        var store = new Store(); var applier = new Applier(); var transitions = new Transitions();
        var service = new DisplayProfileService(new Displays(), store, applier, transitions);
        var profile = await service.CaptureAsync("Main");
        var result = await service.ApplyAsync(profile.Id);
        Assert.AreEqual(ProfileApplyStatus.Applied, result.Status);
        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(Identity, applier.Profile!.Displays.Single().DisplayId);
        Assert.AreEqual(1, transitions.Before); Assert.AreEqual(1, transitions.After);
    }

    [TestMethod]
    public async Task Apply_creates_correlation_at_application_boundary_and_logs_complete_final_state()
    {
        var store = new Store(); var applier = new Applier(); var logger = new RecordingLogger<DisplayProfileService>();
        var service = new DisplayProfileService(new Displays(), store, applier, new Transitions(), logger: logger);
        var profile = await service.CaptureAsync("Main");

        var result = await service.ApplyAsync(profile.Id);

        Assert.IsTrue(result.Succeeded);
        Assert.IsNotNull(applier.Context);
        var transactionEntries = logger.Entries.Where(entry => entry.ContainsKey("TransactionId")).ToArray();
        Assert.IsTrue(transactionEntries.Length >= 4);
        Assert.IsTrue(transactionEntries.All(entry =>
            Equals(applier.Context.TransactionId, entry["TransactionId"])));
        var final = transactionEntries.Last();
        Assert.AreEqual(ProfileApplyStatus.Applied, final["Outcome"]);
        Assert.AreEqual(false, final["NativeMutationAttempted"]);
        Assert.AreEqual(false, final["RollbackAttempted"]);
        Assert.AreEqual(false, final["RollbackSucceeded"]);
        Assert.AreEqual(true, final["FinalTopologyVerified"]);
    }

    [TestMethod]
    public void Applied_without_final_topology_verification_is_not_successful()
    {
        var result = new ProfileApplyResult(ProfileApplyStatus.Applied, ["fixture"]);

        Assert.IsFalse(result.Succeeded);
    }

    [TestMethod]
    public async Task Rolled_back_apply_remains_inside_wallpaper_transition_protection()
    {
        var store = new Store(); var transitions = new Transitions();
        var service = new DisplayProfileService(new Displays(), store,
            new ResultApplier(new(ProfileApplyStatus.RolledBack, ["fixture"], true, true, true, true)), transitions);
        var profile = await service.CaptureAsync("Main");

        var result = await service.ApplyAsync(profile.Id);

        Assert.AreEqual(ProfileApplyStatus.RolledBack, result.Status);
        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(1, transitions.Before);
        Assert.AreEqual(1, transitions.After);
    }

    [TestMethod]
    public async Task Apply_when_applier_throws_still_ends_wallpaper_transition()
    {
        var store = new Store(); var transitions = new Transitions();
        var service = new DisplayProfileService(new Displays(), store,
            new ThrowingApplier(new InvalidOperationException("fixture")), transitions);
        var profile = await service.CaptureAsync("Main");

        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => service.ApplyAsync(profile.Id));

        Assert.AreEqual(1, transitions.Before);
        Assert.AreEqual(1, transitions.After);
    }

    [TestMethod]
    public async Task Display_profile_exception_from_applier_propagates_and_still_ends_wallpaper_transition()
    {
        var store = new Store(); var transitions = new Transitions();
        var service = new DisplayProfileService(new Displays(), store,
            new ThrowingApplier(new DisplayProfileException("post-transition fixture")), transitions);
        var profile = await service.CaptureAsync("Main");

        var exception = await Assert.ThrowsExceptionAsync<DisplayProfileException>(() => service.ApplyAsync(profile.Id));

        Assert.AreEqual("post-transition fixture", exception.Message);
        Assert.AreEqual(1, transitions.Before);
        Assert.AreEqual(1, transitions.After);
    }

    [TestMethod]
    public async Task Apply_when_applier_observes_cancellation_still_ends_wallpaper_transition()
    {
        var store = new Store(); var transitions = new Transitions();
        using var cancellation = new CancellationTokenSource();
        var service = new DisplayProfileService(new Displays(), store,
            new CancelingApplier(cancellation), transitions);
        var profile = await service.CaptureAsync("Main");

        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => service.ApplyAsync(profile.Id, cancellation.Token));

        Assert.AreEqual(1, transitions.Before);
        Assert.AreEqual(1, transitions.After);
    }

    [TestMethod]
    public async Task Unknown_required_identity_is_rejected_before_native_apply()
    {
        var now = DateTimeOffset.UtcNow;
        var profile = new DisplayProfile(Guid.NewGuid(), "Missing", [new(DisplayIdentity.Create(), true, true,
            new(0, 0), new(1920, 1080), new(60, 1), DisplayOrientation.Landscape)], now, now);
        var store = new Store { Items = [profile] }; var applier = new Applier();
        var result = await new DisplayProfileService(new Displays(), store, applier, new Transitions()).ApplyAsync(profile.Id);
        Assert.AreEqual(ProfileApplyStatus.Unavailable, result.Status);
        Assert.IsNull(applier.Profile);
    }

    private sealed class Displays : IDisplayProvider
    {
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
        {
            var detected = new DetectedDisplay(42, "Fixture", "transient-path", true, true, new(1080, 1920),
                new(60000, 1000), new(0, 0), DisplayOrientation.PortraitFlipped, DisplayConnection.DisplayPort, "ABC", "1");
            var evidence = new DisplayIdentityEvidence { Manufacturer = "ABC", Product = "1", SerialNumber = "SERIAL" };
            var resolution = new DisplayIdentityResolution(Identity, IdentityResult.Matched, IdentityConfidence.Exact, "Fixture", []);
            var known = new KnownDisplay(Identity, "Fixture", evidence, IdentityConfidence.Exact,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null);
            return Task.FromResult(new DisplaySnapshot(DateTimeOffset.UtcNow,
                [new DisplayEntry(detected, []) { Identity = resolution, IdentityEvidence = evidence }], [])
                { KnownDisplays = [new(known, true)] });
        }
    }

    private sealed class InternalPanelDisplays : IDisplayProvider
    {
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
        {
            var detected = new DetectedDisplay(1, "Internal panel", "panel-path", true, true,
                new(2560, 1600), new(60, 1), new(0, 0), DisplayOrientation.Landscape,
                DisplayConnection.Internal, "LEN", "40A6");
            var evidence = new DisplayIdentityEvidence
            {
                Manufacturer = "LEN", Product = "40A6", DeviceInstanceId = "panel-device",
                ContainerId = "machine-container", EdidHash = "EDID-HASH",
                HardwareIds = ["MONITOR\\LEN40A6"], IsInternal = true, MonitorPathCorrelated = true
            };
            var connection = new DisplayConnectionEvidence(DisplayConnection.Internal, "panel-path", "adapter-path",
                "target-luid", "DISPLAY1", 0, 0, 0);
            return Task.FromResult(new DisplaySnapshot(DateTimeOffset.UtcNow,
                [new DisplayEntry(detected, []) { IdentityEvidence = evidence, ConnectionEvidence = connection }], []));
        }
    }

    private sealed class RegistryStore : IDisplayRegistryStore, IDisplayRegistrySession
    {
        public KnownDisplay[] Items { get; private set; } = [];
        public IReadOnlyList<KnownDisplay> Displays => Items;
        public Task<IDisplayRegistrySession> OpenAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IDisplayRegistrySession>(this);
        public Task SaveAsync(IReadOnlyList<KnownDisplay> displays, CancellationToken cancellationToken = default)
        {
            Items = displays.ToArray();
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Store : IDisplayProfileStore, IDisplayProfileStoreSession
    {
        public DisplayProfile[] Items = [];
        public int SaveCalls;
        public IReadOnlyList<DisplayProfile> Profiles => Items;
        public Task<IDisplayProfileStoreSession> OpenAsync(CancellationToken cancellationToken = default) => Task.FromResult<IDisplayProfileStoreSession>(this);
        public Task SaveAsync(IReadOnlyList<DisplayProfile> profiles, CancellationToken cancellationToken = default)
        { SaveCalls++; Items = profiles.ToArray(); return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Applier : IDisplayProfileApplier
    {
        public DisplayProfile? Profile;
        public DisplayProfileApplyContext? Context;
        public Task<ProfileApplyResult> ApplyAsync(DisplayProfile profile, IReadOnlyList<KnownDisplay> knownDisplays,
            DisplayProfileApplyContext context, CancellationToken cancellationToken = default)
        { Profile = profile; Context = context; return Task.FromResult(new ProfileApplyResult(ProfileApplyStatus.Applied, ["ok"],
            FinalTopologyVerified: true)); }
    }

    private sealed class ThrowingApplier(Exception exception) : IDisplayProfileApplier
    {
        public Task<ProfileApplyResult> ApplyAsync(DisplayProfile profile, IReadOnlyList<KnownDisplay> knownDisplays,
            DisplayProfileApplyContext context, CancellationToken cancellationToken = default) =>
            Task.FromException<ProfileApplyResult>(exception);
    }

    private sealed class ResultApplier(ProfileApplyResult result) : IDisplayProfileApplier
    {
        public Task<ProfileApplyResult> ApplyAsync(DisplayProfile profile, IReadOnlyList<KnownDisplay> knownDisplays,
            DisplayProfileApplyContext context, CancellationToken cancellationToken = default) => Task.FromResult(result);
    }

    private sealed class CancelingApplier(CancellationTokenSource cancellation) : IDisplayProfileApplier
    {
        public Task<ProfileApplyResult> ApplyAsync(DisplayProfile profile, IReadOnlyList<KnownDisplay> knownDisplays,
            DisplayProfileApplyContext context, CancellationToken cancellationToken = default)
        {
            cancellation.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            throw new AssertFailedException("The applier did not observe cancellation.");
        }
    }

    private sealed class Transitions : IProfileTransitionCoordinator
    {
        public int Before, After;
        public void BeginProfileTransition() => Before++;
        public void BeginPostApplyConvergence() => After++;
    }

    private sealed class Dependencies : IProfileHotkeyDependencies
    {
        public int Count;
        public Guid? Removed;
        public int CountForProfile(Guid profileId) => Count;
        public Task RemoveForProfileAsync(Guid profileId, CancellationToken cancellationToken = default)
        { cancellationToken.ThrowIfCancellationRequested(); Removed = profileId; return Task.CompletedTask; }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<Dictionary<string, object?>> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add(
                state is IEnumerable<KeyValuePair<string, object?>> values
                    ? values.ToDictionary(pair => pair.Key, pair => pair.Value)
                    : []);
    }
}
