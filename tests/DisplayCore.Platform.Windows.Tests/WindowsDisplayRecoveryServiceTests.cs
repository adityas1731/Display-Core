using DisplayCore.Application.Displays;
using DisplayCore.Application.Profiles;
using DisplayCore.Platform.Windows.Displays;
using DisplayCore.Platform.Windows.Profiles;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class WindowsDisplayRecoveryServiceTests
{
    [TestMethod]
    public void Inactive_list_includes_only_connected_disabled_targets()
    {
        var active = Path(1, available: true, active: true);
        var disabled = Path(2, available: true);
        var unplugged = Path(3, available: false);

        var result = NativeDisplayRecoveryApi.InactiveTargets([active, disabled, unplugged], [active]);

        Assert.AreEqual(1, result.Length);
        Assert.AreEqual(2u, result[0].Target.Id);
        Assert.AreEqual(2, NativeDisplayRecoveryApi.ConnectedTargets([active, disabled, unplugged]).Length,
            "The list and Enable all displays must use the same current availability rule.");
    }

    [TestMethod]
    public void Multiple_possible_source_paths_do_not_duplicate_a_disabled_monitor()
    {
        var first = Path(2, available: false, source: 1);
        var second = Path(2, available: true, source: 2);
        var third = Path(2, available: true, source: 3);

        var result = NativeDisplayRecoveryApi.InactiveTargets([first, second, third], []);

        Assert.AreEqual(1, result.Length);
        Assert.IsTrue(result[0].Target.Available != 0);
    }

    [TestMethod]
    public void Inactive_alternative_route_for_an_active_target_is_excluded()
    {
        var alternative = Path(1, available: true, source: 2);
        var active = Path(1, available: true, active: true);

        Assert.AreEqual(0, NativeDisplayRecoveryApi.InactiveTargets([alternative, active], [active]).Length);
        Assert.AreEqual(0, NativeDisplayRecoveryApi.InactiveTargets([alternative], [active]).Length,
            "Fresh active paths must take precedence during asynchronous topology changes.");
    }

    [TestMethod]
    public void Same_target_number_on_different_adapters_is_not_collapsed()
    {
        var result = NativeDisplayRecoveryApi.InactiveTargets(
            [Path(1, available: true, adapter: 1), Path(1, available: true, adapter: 2)], []);

        Assert.AreEqual(2, result.Length);
    }

    [TestMethod]
    public void All_active_or_unplugged_targets_produce_an_empty_inactive_list()
    {
        var active = Path(1, available: true, active: true);
        Assert.AreEqual(0, NativeDisplayRecoveryApi.InactiveTargets(
            [active, Path(2, available: false)], [active]).Length);
        Assert.AreEqual(0, NativeDisplayRecoveryApi.InactiveTargets([], []).Length);
    }

    [TestMethod]
    public async Task Read_only_inactive_discovery_uses_fresh_recovery_state_and_never_mutates_windows()
    {
        var disabled = new ConnectedInactiveDisplay("adapter:2", "Connected monitor", "monitor-path");
        var api = new RecoveryApi(
            Topology(active: 1, available: 2) with { InactiveDisplays = [disabled] },
            Topology(active: 1, available: 1));
        var service = new WindowsDisplayRecoveryService(api, new Discovery(), null, TimeProvider.System);

        CollectionAssert.AreEqual(new[] { disabled }, (await service.GetConnectedInactiveDisplaysAsync()).ToArray());
        Assert.AreEqual(0, (await service.GetConnectedInactiveDisplaysAsync()).Count,
            "Unplugged monitors must disappear rather than being retained as history.");
        Assert.AreEqual(0, api.ExtendFlags.Count);
        Assert.AreEqual(0, api.Restores);
    }

    private static CcdNative.PathInfo Path(uint target, bool available, bool active = false,
        uint source = 1, uint adapter = 1) => new()
    {
        Source = new() { Id = source },
        Target = new() { Id = target, Adapter = new() { Low = adapter }, Available = available ? 1 : 0 },
        Flags = active ? CcdNative.PathActive : 0
    };

    [TestMethod]
    public async Task One_active_with_additional_available_targets_requests_extend_and_refreshes_dependents()
    {
        var api = new RecoveryApi(Topology(active: 1, available: 3), Topology(active: 3, available: 3));
        var discovery = new Discovery();
        var convergence = new Convergence();
        var service = new WindowsDisplayRecoveryService(api, discovery, convergence, TimeProvider.System);

        var result = await service.RestoreAllDisplaysAsync();

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.IsTrue(result.Changed);
        Assert.AreEqual(2, api.ExtendFlags.Count);
        Assert.IsTrue((api.ExtendFlags[0] & CcdNative.Validate) != 0);
        Assert.IsTrue((api.ExtendFlags[1] & CcdNative.Apply) != 0);
        Assert.IsTrue(api.ExtendFlags.All(flags => (flags & CcdNative.UseSupplied) != 0));
        Assert.IsTrue(api.ExtendFlags.All(flags => (flags & CcdNative.TopologyExtend) == 0),
            "Recalling the last extended layout can leave a connected display disabled.");
        Assert.IsTrue(api.ExtendFlags.All(flags => (flags & CcdNative.AllowChanges) == 0),
            "The current active source modes must not be silently adjusted.");
        Assert.IsTrue(api.ExtendFlags.All(flags => (flags & CcdNative.PathPersistIfRequired) == 0));
        Assert.IsTrue((api.ExtendFlags[0] & CcdNative.SaveToDatabase) == 0);
        Assert.IsTrue((api.ExtendFlags[1] & CcdNative.SaveToDatabase) != 0);
        Assert.AreEqual(3, api.ExtendedConfigurations[0].Paths.Length);
        Assert.AreSame(api.ExtendedConfigurations[0], api.ExtendedConfigurations[1],
            "Apply must use the same explicit topology that passed validation.");
        Assert.AreEqual(1, discovery.Reads);
        Assert.AreEqual(1, convergence.Begins);
        Assert.AreEqual(0, api.Restores);
    }

    [TestMethod]
    public async Task Single_available_display_is_a_benign_no_op()
    {
        var api = new RecoveryApi(Topology(active: 1, available: 1));
        var service = new WindowsDisplayRecoveryService(api, new Discovery(), null, TimeProvider.System);

        var result = await service.RestoreAllDisplaysAsync();

        Assert.IsTrue(result.Succeeded);
        Assert.IsFalse(result.Changed);
        Assert.AreEqual(0, api.ExtendFlags.Count);
        StringAssert.Contains(result.Message, "Only one display");
    }

    [TestMethod]
    public async Task Native_validation_failure_is_surfaced_without_mutation()
    {
        var api = new RecoveryApi(Topology(active: 1, available: 2)) { ValidationResult = 87 };
        var service = new WindowsDisplayRecoveryService(api, new Discovery(), null, TimeProvider.System);

        var result = await service.RestoreAllDisplaysAsync();

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(result.NativeMutationAttempted);
        Assert.AreEqual(1, api.ExtendFlags.Count);
        Assert.AreEqual(0, api.Restores);
        StringAssert.Contains(result.Message, "Windows error 87");
    }

    [TestMethod]
    public async Task Unverified_apply_restores_the_captured_active_topology()
    {
        var snapshots = new List<CcdRecoverySnapshot> { Topology(active: 1, available: 2) };
        snapshots.AddRange(Enumerable.Repeat(Topology(active: 1, available: 2), 5));
        var api = new RecoveryApi(snapshots.ToArray());
        var service = new WindowsDisplayRecoveryService(api, new Discovery(), null, TimeProvider.System);

        var result = await service.RestoreAllDisplaysAsync();

        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.NativeMutationAttempted);
        Assert.IsTrue(result.RollbackAttempted);
        Assert.IsTrue(result.RollbackSucceeded);
        Assert.AreEqual(1, api.Restores);
        StringAssert.Contains(result.Message, "previous layout was restored");
    }

    [TestMethod]
    public async Task Matching_active_count_with_a_different_target_does_not_pass_verification()
    {
        var before = Topology(active: 1, available: 2);
        var wrong = Topology(active: 2, available: 2);
        wrong.ActiveConfiguration.Paths[1].Target.Id = 99;
        var api = new RecoveryApi([before, .. Enumerable.Repeat(wrong, 5)]);
        var discovery = new Discovery();
        var service = new WindowsDisplayRecoveryService(api, discovery, null, TimeProvider.System);

        var result = await service.RestoreAllDisplaysAsync();

        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.RollbackSucceeded);
        Assert.AreEqual(1, api.Restores);
        Assert.AreEqual(0, discovery.Reads);
    }

    [TestMethod]
    public async Task Wrong_target_after_rollback_is_not_reported_as_restored()
    {
        var before = Topology(active: 1, available: 2);
        var wrong = Topology(active: 1, available: 2);
        wrong.ActiveConfiguration.Paths[0].Target.Id = 99;
        var api = new RecoveryApi([before, .. Enumerable.Repeat(before, 5)]) { RestoreSnapshotOverride = wrong };
        var service = new WindowsDisplayRecoveryService(api, new Discovery(), null, TimeProvider.System);

        var result = await service.RestoreAllDisplaysAsync();

        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.RollbackAttempted);
        Assert.IsFalse(result.RollbackSucceeded);
        StringAssert.Contains(result.Message, "couldn't restore");
    }

    [TestMethod]
    public async Task Apply_error_rolls_back_and_restores_the_persisted_configuration()
    {
        var api = new RecoveryApi(Topology(active: 1, available: 2)) { ApplyResult = 31 };
        var service = new WindowsDisplayRecoveryService(api, new Discovery(), null, TimeProvider.System);

        var result = await service.RestoreAllDisplaysAsync();

        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.NativeMutationAttempted);
        Assert.IsTrue(result.RollbackSucceeded);
        Assert.IsTrue((api.RestoreFlags & CcdNative.SaveToDatabase) != 0);
    }

    [TestMethod]
    public async Task Unavailable_route_graph_fails_before_native_validation_or_mutation()
    {
        var before = Topology(active: 1, available: 2);
        before.AvailablePaths[1].Source.Id = before.AvailablePaths[0].Source.Id;
        var api = new RecoveryApi(before);
        var service = new WindowsDisplayRecoveryService(api, new Discovery(), null, TimeProvider.System);

        var result = await service.RestoreAllDisplaysAsync();

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(result.NativeMutationAttempted);
        Assert.AreEqual(0, api.ExtendFlags.Count);
        Assert.AreEqual(0, api.Restores);
    }

    private static CcdRecoverySnapshot Topology(int active, int available)
    {
        var paths = Enumerable.Range(1, available).Select(index =>
        {
            var path = Path((uint)index, available: true, active: index <= active, source: (uint)index);
            path.Source.ModeIndex = (uint)(index - 1);
            path.Target.Rotation = 1;
            path.Target.RefreshRate = new() { Numerator = 60, Denominator = 1 };
            path.Target.ScanLineOrdering = 1;
            return path;
        }).ToArray();
        var modes = paths.Take(active).Select((path, index) => new CcdNative.ModeInfo
        {
            Type = 1, Id = path.Source.Id, Adapter = path.Source.Adapter,
            Source = new() { Width = 1920, Height = 1080, PixelFormat = 4, X = index * 1920, Y = 0 }
        }).ToArray();
        return new(active, available, new(paths.Take(active).ToArray(), modes)) { AvailablePaths = paths };
    }

    private sealed class RecoveryApi(params CcdRecoverySnapshot[] snapshots) : IDisplayRecoveryApi
    {
        private readonly Queue<CcdRecoverySnapshot> _snapshots = new(snapshots);
        private readonly CcdRecoverySnapshot _baseline = snapshots.First();
        private CcdRecoverySnapshot _last = snapshots.Last();
        public List<uint> ExtendFlags { get; } = [];
        public List<CcdRecoveryConfiguration> ExtendedConfigurations { get; } = [];
        public int ValidationResult { get; set; }
        public int ApplyResult { get; set; }
        public int RestoreResult { get; set; }
        public uint RestoreFlags { get; private set; }
        public CcdRecoverySnapshot? RestoreSnapshotOverride { get; init; }
        public int Restores;

        public CcdRecoverySnapshot Read(CancellationToken cancellationToken)
        {
            if (_snapshots.Count > 0) _last = _snapshots.Dequeue();
            return _last;
        }

        public CcdNative.Size2D PreferredSize(CcdNative.PathInfo path) => new() { Width = 1920, Height = 1080 };

        public int SetExtended(CcdRecoveryConfiguration configuration, uint flags)
        {
            ExtendFlags.Add(flags);
            ExtendedConfigurations.Add(configuration);
            return (flags & CcdNative.Validate) != 0 ? ValidationResult : ApplyResult;
        }

        public int Restore(CcdRecoveryConfiguration configuration, uint flags)
        {
            Restores++;
            RestoreFlags = flags;
            _snapshots.Clear();
            _last = RestoreSnapshotOverride ?? _baseline;
            return RestoreResult;
        }
    }

    private sealed class Discovery : IDisplayProvider
    {
        public int Reads;
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult(new DisplaySnapshot(DateTimeOffset.UtcNow, [], []));
        }
    }

    private sealed class Convergence : IDisplayConvergenceSource
    {
        public int Begins;
        public void BeginConvergence() => Begins++;
        public void Reconciled(DisplaySnapshot snapshot) { }
    }
}
