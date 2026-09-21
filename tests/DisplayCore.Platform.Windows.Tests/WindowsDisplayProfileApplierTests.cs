using System.Runtime.InteropServices;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;
using DisplayCore.Platform.Windows.Displays;
using DisplayCore.Platform.Windows.Profiles;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class WindowsDisplayProfileApplierTests
{
    private static readonly DisplayIdentity Identity = DisplayIdentity.Create();
    private static readonly DisplayProfileApplyContext Context = new("test-txn");
    private static readonly DisplayIdentityEvidence Evidence = new()
        { Manufacturer = "DEL", Product = "A1", SerialNumber = "UNIQUE" };

    [TestMethod]
    public async Task Exact_identity_builds_validates_applies_and_verifies_requested_topology()
    {
        var api = new Api([Endpoint(Evidence)]); var profile = Profile();
        var mismatch = MatchingDisplay() with { Display = MatchingDisplay().Display with { Resolution = new(1920, 1080) } };
        var result = await new WindowsDisplayProfileApplier(api, new Verification([mismatch], [MatchingDisplay()]), TimeProvider.System)
            .ApplyAsync(profile, [Known()], Context, default);

        Assert.AreEqual(ProfileApplyStatus.Applied, result.Status);
        Assert.IsTrue(result.Succeeded);
        Assert.IsTrue(result.NativeMutationAttempted);
        Assert.IsFalse(result.RollbackAttempted);
        Assert.IsFalse(result.RollbackSucceeded);
        Assert.IsTrue(result.FinalTopologyVerified);
        Assert.AreEqual(2, api.Calls.Count);
        Assert.IsTrue((api.Calls[0].Flags & CcdNative.Validate) != 0);
        Assert.IsTrue((api.Calls[1].Flags & CcdNative.Apply) != 0);
        Assert.AreEqual(4u, api.Calls[0].Paths.Single().Target.Rotation);
        Assert.AreEqual(1u, api.Calls[0].Paths.Single().Target.ScanLineOrdering);
        Assert.AreEqual(1920u, api.Calls[0].Modes.Single().Source.Width);
        Assert.AreEqual(1080u, api.Calls[0].Modes.Single().Source.Height);
    }

    [TestMethod]
    public async Task Already_matching_topology_is_a_successful_no_op()
    {
        var api = new Api([Endpoint(Evidence)]);
        var result = await new WindowsDisplayProfileApplier(api, new Verification([MatchingDisplay()]), TimeProvider.System)
            .ApplyAsync(Profile(), [Known()], Context, default);
        Assert.AreEqual(ProfileApplyStatus.Applied, result.Status);
        Assert.IsTrue(result.Succeeded);
        Assert.IsFalse(result.NativeMutationAttempted);
        Assert.IsFalse(result.RollbackAttempted);
        Assert.IsFalse(result.RollbackSucceeded);
        Assert.IsTrue(result.FinalTopologyVerified);
        Assert.AreEqual(0, api.Calls.Count);
    }

    [TestMethod]
    public async Task One_active_to_three_enabled_uses_current_all_path_routes_and_valid_virtual_indexes()
    {
        var identities = new[] { DisplayIdentity.Create(), DisplayIdentity.Create(), DisplayIdentity.Create() };
        var evidence = identities.Select((_, index) => new DisplayIdentityEvidence
            { Manufacturer = "MFG", Product = "MODEL", SerialNumber = "SERIAL-" + index }).ToArray();
        var endpoints = identities.Select((_, index) => Endpoint(evidence[index], (uint)(index + 1),
            adapter: (uint)(100 + index), active: index == 0)).ToArray();
        var now = DateTimeOffset.UtcNow;
        var profile = new DisplayProfile(Guid.NewGuid(), "All 3", identities.Select((id, index) => new DisplayProfileTarget(
            id, true, index == 0, new(index == 0 ? 0 : index * 1920, 0),
            index == 1 ? new(1080, 1920) : new(1920, 1080), new(60, 1),
            index == 1 ? DisplayOrientation.PortraitFlipped : DisplayOrientation.Landscape)).ToArray(), now, now);
        var known = identities.Select((id, index) => new KnownDisplay(id, "Display " + index, evidence[index],
            IdentityConfidence.Exact, now, now, null)).ToArray();
        var before = endpoints.Take(1).Select(endpoint => new DisplayEntry(endpoint.Observation.Display, [])
            { IdentityEvidence = endpoint.Observation.Evidence }).ToArray();
        var after = endpoints.Select((endpoint, index) => new DisplayEntry(endpoint.Observation.Display with
            { IsActive = true, IsPrimary = index == 0, Position = new(index == 0 ? 0 : index * 1920, 0),
                Resolution = index == 1 ? new(1080, 1920) : new(1920, 1080),
                Orientation = index == 1 ? DisplayOrientation.PortraitFlipped : DisplayOrientation.Landscape }, [])
            { IdentityEvidence = endpoint.Observation.Evidence }).ToArray();
        var api = new Api(endpoints);

        var result = await new WindowsDisplayProfileApplier(api, new Verification(before, after), TimeProvider.System)
            .ApplyAsync(profile, known, Context, default);

        Assert.AreEqual(ProfileApplyStatus.Applied, result.Status);
        var validation = api.Calls[0];
        Assert.AreEqual(3, validation.Paths.Length);
        Assert.AreEqual(3, validation.Modes.Length);
        for (var index = 0; index < 3; index++)
        {
            Assert.AreEqual(0xffffu, validation.Paths[index].Source.ModeIndex & 0xffffu);
            Assert.AreEqual((uint)index, validation.Paths[index].Source.ModeIndex >> 16);
            Assert.AreEqual(validation.Paths[index].Source.Adapter.ToString(), validation.Modes[index].Adapter.ToString());
            Assert.AreEqual(validation.Paths[index].Source.Id, validation.Modes[index].Id);
            Assert.AreEqual(1u, validation.Paths[index].Target.ScanLineOrdering);
            Assert.AreEqual(9u, validation.Paths[index].Flags);
        }
        Assert.AreEqual(1920u, validation.Modes[1].Source.Width);
        Assert.AreEqual(1080u, validation.Modes[1].Source.Height);
        Assert.AreEqual(4u, validation.Paths[1].Target.Rotation);
    }

    [TestMethod]
    public async Task Translation_and_excluded_middle_gap_do_not_trigger_false_rollback()
    {
        var identities = new[] { DisplayIdentity.Create(), DisplayIdentity.Create(), DisplayIdentity.Create() };
        var evidence = identities.Select((_, index) => new DisplayIdentityEvidence
            { Manufacturer = "MFG", Product = "MODEL", SerialNumber = "SUBSET-" + index }).ToArray();
        var first = Endpoint(evidence[0], target: 1, adapter: 7, active: true);
        var third = Endpoint(evidence[2], target: 3, adapter: 9, active: false);
        var now = DateTimeOffset.UtcNow;
        var profile = new DisplayProfile(Guid.NewGuid(), "Laptop and vertical", [
            new(identities[0], true, true, new(0, 0), new(1080, 1920), new(60000, 1000), DisplayOrientation.PortraitFlipped),
            new(identities[1], false, false, new(1920, 0), new(1080, 1920), new(60000, 1000), DisplayOrientation.PortraitFlipped),
            new(identities[2], true, false, new(3840, 0), new(1080, 1920), new(60000, 1000), DisplayOrientation.PortraitFlipped)
        ], now, now);
        var known = identities.Select((id, index) => new KnownDisplay(id, "Display " + index, evidence[index],
            IdentityConfidence.Exact, now, now, null)).ToArray();
        var before = new DisplayEntry(first.Observation.Display, []) { IdentityEvidence = evidence[0] };
        var afterFirst = before with { Display = before.Display with { Position = new(-1080, 0) } };
        var afterThird = new DisplayEntry(third.Observation.Display with
        {
            IsActive = true,
            IsPrimary = false,
            Position = new(840, 0)
        }, []) { IdentityEvidence = evidence[2] };
        var api = new Api([first, third]);

        var result = await new WindowsDisplayProfileApplier(api,
                new Verification([before], [afterFirst, afterThird]), TimeProvider.System)
            .ApplyAsync(profile, known, Context, default);

        Assert.AreEqual(ProfileApplyStatus.Applied, result.Status);
        Assert.IsTrue(result.Succeeded);
        Assert.IsFalse(result.RollbackAttempted);
        Assert.AreEqual(2, api.Calls.Count);
        Assert.IsTrue(result.Diagnostics.Any(item => item.Contains("canonical topology is equivalent")));
    }

    [TestMethod]
    public async Task Route_selection_ignores_unavailable_route_for_same_physical_target()
    {
        var endpoint = Endpoint(Evidence);
        var unavailable = endpoint.Routes.Single();
        unavailable.Flags = 0;
        unavailable.Source.Id = 10;
        unavailable.Target.Available = 0;
        var available = unavailable;
        available.Source.Id = 11;
        available.Target.Available = 1;
        var api = new Api([new([unavailable, available], endpoint.Observation)]);
        var mismatch = MatchingDisplay() with { Display = MatchingDisplay().Display with { Resolution = new(1920, 1080) } };

        var result = await new WindowsDisplayProfileApplier(api, new Verification([mismatch], [MatchingDisplay()]), TimeProvider.System)
            .ApplyAsync(Profile(), [Known()], Context, default);

        Assert.AreEqual(ProfileApplyStatus.Applied, result.Status);
        Assert.AreEqual(11u, api.Calls[0].Paths.Single().Source.Id);
    }

    [TestMethod]
    public async Task Unavailable_route_cannot_avoid_a_collision_between_usable_sources()
    {
        var firstId = DisplayIdentity.Create();
        var secondId = DisplayIdentity.Create();
        var firstEvidence = new DisplayIdentityEvidence
            { Manufacturer = "MFG", Product = "MODEL", SerialNumber = "FIRST" };
        var secondEvidence = new DisplayIdentityEvidence
            { Manufacturer = "MFG", Product = "MODEL", SerialNumber = "SECOND" };
        var first = Endpoint(firstEvidence, target: 1, adapter: 7, active: true);
        var secondBase = Endpoint(secondEvidence, target: 2, adapter: 7, active: false);
        var unavailable = secondBase.Routes.Single();
        unavailable.Source.Id = 1;
        unavailable.Target.Available = 0;
        var available = unavailable;
        available.Source.Id = first.Routes.Single().Source.Id;
        available.Target.Available = 1;
        var second = new CcdProfileEndpoint([unavailable, available], secondBase.Observation);
        var now = DateTimeOffset.UtcNow;
        var profile = new DisplayProfile(Guid.NewGuid(), "Collision", [
            new(firstId, true, true, new(0, 0), new(1920, 1080), new(60, 1), DisplayOrientation.Landscape),
            new(secondId, true, false, new(1920, 0), new(1920, 1080), new(60, 1), DisplayOrientation.Landscape)
        ], now, now);
        var known = new[]
        {
            new KnownDisplay(firstId, "First", firstEvidence, IdentityConfidence.Exact, now, now, null),
            new KnownDisplay(secondId, "Second", secondEvidence, IdentityConfidence.Exact, now, now, null)
        };
        var api = new Api([first, second]);

        var result = await new WindowsDisplayProfileApplier(api, new Verification([]), TimeProvider.System)
            .ApplyAsync(profile, known, Context, default);

        Assert.AreEqual(ProfileApplyStatus.FailedBeforeMutation, result.Status);
        Assert.IsTrue(result.Diagnostics.Any(item => item.Contains("collision-free")));
        Assert.AreEqual(0, api.Calls.Count);
    }

    [TestMethod]
    public async Task Native_validation_failure_stops_before_apply()
    {
        var api = new Api([Endpoint(Evidence)]) { Results = new Queue<int>([87]) };
        var result = await new WindowsDisplayProfileApplier(api, new Verification([MatchingDisplay() with
            { Display = MatchingDisplay().Display with { Resolution = new(1920, 1080) } }]), TimeProvider.System)
            .ApplyAsync(Profile(), [Known()], Context, default);
        Assert.AreEqual(ProfileApplyStatus.FailedBeforeMutation, result.Status);
        Assert.AreEqual(1, api.Calls.Count);
    }

    [TestMethod]
    public async Task Post_apply_mismatch_rolls_back_instead_of_reporting_success()
    {
        var mismatched = MatchingDisplay() with { Display = MatchingDisplay().Display with { Resolution = new(1920, 1080) } };
        var result = await new WindowsDisplayProfileApplier(new Api([Endpoint(Evidence)]), new Verification([mismatched]), TimeProvider.System)
            .ApplyAsync(Profile(), [Known()], Context, default);
        Assert.AreEqual(ProfileApplyStatus.RolledBack, result.Status);
        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.RollbackSucceeded);
        Assert.IsTrue(result.Diagnostics.Any(item => item.Contains("resolution")));
    }

    [TestMethod]
    public async Task Missing_required_target_is_unavailable_without_native_mutation()
    {
        var api = new Api([]);
        var known = Known() with
        {
            FriendlyName = "Samsung Odyssey G7",
            LastConnection = new(DisplayConnection.DisplayPort, null, null, null, null, null, null, null)
        };
        var result = await new WindowsDisplayProfileApplier(api, new Verification([MatchingDisplay()]), TimeProvider.System)
            .ApplyAsync(Profile(), [known], Context, default);
        Assert.AreEqual(ProfileApplyStatus.Unavailable, result.Status);
        Assert.AreEqual(0, api.Calls.Count);
        var diagnostic = result.Diagnostics.Single(item => item.Contains("Required display unavailable", StringComparison.Ordinal));
        StringAssert.Contains(diagnostic, $"displayId=\"{Identity}\"");
        StringAssert.Contains(diagnostic, "name=\"Samsung Odyssey G7\"");
        StringAssert.Contains(diagnostic, "connector=\"DisplayPort\"");
    }

    [TestMethod]
    public async Task Indistinguishable_targets_are_ambiguous_without_native_mutation()
    {
        var api = new Api([Endpoint(Evidence, 1), Endpoint(Evidence, 2)]);
        var result = await new WindowsDisplayProfileApplier(api, new Verification([MatchingDisplay()]), TimeProvider.System)
            .ApplyAsync(Profile(), [Known()], Context, default);
        Assert.AreEqual(ProfileApplyStatus.Ambiguous, result.Status);
        Assert.AreEqual(0, api.Calls.Count);
    }

    [TestMethod]
    public void New_ccd_native_layouts_match_windows_abi()
    {
        Assert.AreEqual(8, Marshal.SizeOf<CcdNative.Size2D>());
        Assert.AreEqual(48, Marshal.SizeOf<CcdNative.VideoSignalInfo>());
        Assert.AreEqual(48, Marshal.SizeOf<CcdNative.TargetMode>());
        Assert.AreEqual(8, Marshal.SizeOf<CcdNative.PointL>());
        Assert.AreEqual(16, Marshal.SizeOf<CcdNative.Rect>());
        Assert.AreEqual(40, Marshal.SizeOf<CcdNative.DesktopImageInfo>());
        Assert.AreEqual(16, Marshal.OffsetOf<CcdNative.ModeInfo>(nameof(CcdNative.ModeInfo.Target)).ToInt32());
        Assert.AreEqual(16, Marshal.OffsetOf<CcdNative.ModeInfo>(nameof(CcdNative.ModeInfo.DesktopImage)).ToInt32());
        Assert.AreEqual(64, Marshal.SizeOf<CcdNative.ModeInfo>());
    }

    private static DisplayProfile Profile()
    {
        var now = DateTimeOffset.UtcNow;
        return new(Guid.NewGuid(), "Portrait", [new(Identity, true, true, new(0, 0), new(1080, 1920),
            new(60000, 1000), DisplayOrientation.PortraitFlipped)], now, now);
    }

    private static KnownDisplay Known() => new(Identity, "Dell", Evidence, IdentityConfidence.Exact,
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null);

    private static CcdProfileEndpoint Endpoint(DisplayIdentityEvidence evidence, uint target = 1,
        uint adapter = 7, bool active = true)
    {
        var path = new CcdNative.PathInfo
        {
            Source = new() { Adapter = new() { Low = adapter }, Id = 0 },
            Target = new() { Adapter = new() { Low = adapter }, Id = target, Rotation = 1, Available = 1 },
            Flags = active ? 9u : 8u
        };
        var display = new DetectedDisplay((int)target, "Dell", "path-" + target, true, target == 1,
            new(1080, 1920), new(60000, 1000), new(0, 0), DisplayOrientation.PortraitFlipped,
            DisplayConnection.DisplayPort, "DEL", "A1");
        return new([path], new(display, evidence, null));
    }

    private static DisplayEntry MatchingDisplay()
    {
        var display = new DetectedDisplay(99, "Renumbered Dell", "different-current-path", true, true,
            new(1080, 1920), new(60000, 1000), new(0, 0), DisplayOrientation.PortraitFlipped,
            DisplayConnection.DisplayPort, "DEL", "A1");
        return new(display, []) { IdentityEvidence = Evidence };
    }

    private sealed class Api(IReadOnlyList<CcdProfileEndpoint> endpoints) : ICcdProfileApi
    {
        public Queue<int> Results { get; set; } = new([0, 0]);
        public List<(CcdNative.PathInfo[] Paths, CcdNative.ModeInfo[] Modes, uint Flags)> Calls { get; } = [];
        public CcdProfileTopology Read(CancellationToken cancellationToken) => new(endpoints);
        public int Set(CcdNative.PathInfo[] paths, CcdNative.ModeInfo[] modes, uint flags)
        { Calls.Add((paths, modes, flags)); return Results.Count == 0 ? 0 : Results.Dequeue(); }
    }

    private sealed class Verification(params DisplayEntry[][] snapshots) : IDisplayProvider
    {
        private int _index;
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new DisplaySnapshot(DateTimeOffset.UtcNow,
                snapshots[Math.Min(Interlocked.Increment(ref _index) - 1, snapshots.Length - 1)], []));
    }
}
