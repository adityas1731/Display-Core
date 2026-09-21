using DisplayCore.Application.Displays;
using DisplayCore.Application.Profiles;
using DisplayCore.Platform.Windows.Displays;
using DisplayCore.Platform.Windows.Profiles;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class WindowsDisplayRecoveryServiceTests
{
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
        Assert.IsTrue(api.ExtendFlags.All(flags => (flags & CcdNative.TopologyExtend) != 0));
        Assert.IsTrue(api.ExtendFlags.All(flags => (flags & CcdNative.AllowChanges) == 0),
            "A database topology request has no supplied modes for ALLOW_CHANGES to adjust.");
        Assert.IsFalse((api.ExtendFlags[0] & CcdNative.PathPersistIfRequired) != 0,
            "Path persistence is an apply modifier and must not be sent during validation.");
        Assert.IsTrue((api.ExtendFlags[1] & CcdNative.PathPersistIfRequired) != 0);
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

    private static CcdRecoverySnapshot Topology(int active, int available) =>
        new(active, available, new([], []));

    private sealed class RecoveryApi(params CcdRecoverySnapshot[] snapshots) : IDisplayRecoveryApi
    {
        private readonly Queue<CcdRecoverySnapshot> _snapshots = new(snapshots);
        private CcdRecoverySnapshot _last = snapshots.Last();
        public List<uint> ExtendFlags { get; } = [];
        public int ValidationResult { get; set; }
        public int ApplyResult { get; set; }
        public int RestoreResult { get; set; }
        public int Restores;

        public CcdRecoverySnapshot Read(CancellationToken cancellationToken)
        {
            if (_snapshots.Count > 0) _last = _snapshots.Dequeue();
            return _last;
        }

        public int SetExtended(uint flags)
        {
            ExtendFlags.Add(flags);
            return (flags & CcdNative.Validate) != 0 ? ValidationResult : ApplyResult;
        }

        public int Restore(CcdRecoveryConfiguration configuration, uint flags)
        {
            Restores++;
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
