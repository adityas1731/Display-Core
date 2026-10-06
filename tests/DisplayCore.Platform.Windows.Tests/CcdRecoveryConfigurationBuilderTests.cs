using DisplayCore.Application.Displays;
using DisplayCore.Platform.Windows.Displays;
using DisplayCore.Platform.Windows.Profiles;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class CcdRecoveryConfigurationBuilderTests
{
    [TestMethod]
    public void Explicit_layout_includes_connected_disabled_targets_but_not_unplugged_history()
    {
        var active = Path(target: 1, source: 1, active: true);
        var disabled = Path(target: 2, source: 2);
        var unplugged = Path(target: 3, source: 3);
        unplugged.Target.Available = 0;
        var snapshot = Snapshot([active], [active, disabled, unplugged]);

        var result = CcdRecoveryConfigurationBuilder.Build(snapshot, PreferredSize);

        CollectionAssert.AreEqual(new uint[] { 1, 2 }, result.Paths.Select(path => path.Target.Id).ToArray());
        Assert.IsTrue(result.Paths.All(path => (path.Flags & CcdNative.PathActive) != 0));
        Assert.AreEqual(1920, result.Modes[1].Source.X);
        Assert.AreEqual(0, result.Modes[1].Source.Y);
    }

    [TestMethod]
    public void Active_primary_positions_rotation_and_exact_refresh_rate_are_preserved()
    {
        var left = Path(target: 1, source: 1, active: true);
        var primary = Path(target: 2, source: 2, active: true);
        left.Source.ModeIndex = 0;
        primary.Source.ModeIndex = 1;
        primary.Target.Rotation = 4;
        primary.Target.RefreshRate = new() { Numerator = 5994, Denominator = 100 };
        var snapshot = Snapshot([primary, left], [left, primary, Path(target: 3, source: 3)]);
        snapshot.ActiveConfiguration.Modes[0].Source.X = -1920;
        snapshot.ActiveConfiguration.Modes[1].Source.X = 0;

        var result = CcdRecoveryConfigurationBuilder.Build(snapshot, PreferredSize);

        Assert.AreEqual(2u, result.Paths[0].Target.Id, "Existing path priority must be retained.");
        Assert.AreEqual(0, result.Modes[0].Source.X);
        Assert.AreEqual(-1920, result.Modes[1].Source.X);
        Assert.AreEqual(4u, result.Paths[0].Target.Rotation);
        Assert.AreEqual(5994u, result.Paths[0].Target.RefreshRate.Numerator);
        Assert.AreEqual(100u, result.Paths[0].Target.RefreshRate.Denominator);
        Assert.AreEqual(1080, result.Modes[2].Source.X, "Append after the rotated desktop width.");
    }

    [TestMethod]
    public void Source_route_selection_backtracks_instead_of_creating_a_clone_collision()
    {
        var active = Path(target: 1, source: 1, active: true);
        var alternate = Path(target: 1, source: 2);
        var disabled = Path(target: 2, source: 1);
        var snapshot = Snapshot([active], [active, alternate, disabled]);

        var result = CcdRecoveryConfigurationBuilder.Build(snapshot, PreferredSize);

        Assert.AreEqual(2u, result.Paths[0].Source.Id);
        Assert.AreEqual(1u, result.Paths[1].Source.Id);
        Assert.AreEqual(2u, result.Modes[0].Id);
        Assert.AreEqual(1920u, result.Modes[0].Source.Width);
    }

    [TestMethod]
    public void Virtual_mode_indexes_are_rebuilt_and_all_target_indexes_are_invalidated()
    {
        var active = Path(target: 1, source: 1, active: true);
        active.Flags |= CcdNative.PathSupportVirtualMode;
        active.Source.ModeIndex = 0xffff;
        var disabled = Path(target: 2, source: 2);
        disabled.Flags |= CcdNative.PathSupportVirtualMode;
        disabled.Source.ModeIndex = 0;
        disabled.Target.ModeIndex = 0;

        var result = CcdRecoveryConfigurationBuilder.Build(Snapshot([active], [active, disabled]), PreferredSize);

        Assert.AreEqual(0xffffu, result.Paths[0].Source.ModeIndex);
        Assert.AreEqual(0x1ffffu, result.Paths[1].Source.ModeIndex);
        Assert.IsTrue(result.Paths.All(path => path.Target.ModeIndex == uint.MaxValue));
        Assert.AreEqual(0u, result.Paths[1].Target.RefreshRate.Numerator);
        Assert.AreEqual(0u, result.Paths[1].Target.RefreshRate.Denominator);
    }

    [TestMethod]
    public void Same_source_number_on_different_adapters_is_valid()
    {
        var active = Path(target: 1, source: 1, active: true);
        var disabled = Path(target: 1, source: 1);
        disabled.Source.Adapter.Low = disabled.Target.Adapter.Low = 2;

        var result = CcdRecoveryConfigurationBuilder.Build(Snapshot([active], [active, disabled]), PreferredSize);

        Assert.AreEqual(2, result.Paths.Length);
        Assert.AreNotEqual(result.Modes[0].Adapter, result.Modes[1].Adapter);
    }

    [TestMethod]
    public void Inactive_duplicates_do_not_overwrite_the_fresh_active_mode()
    {
        var active = Path(target: 1, source: 1, active: true);
        var stale = Path(target: 1, source: 1);
        stale.Target.Rotation = 2;
        var result = CcdRecoveryConfigurationBuilder.Build(
            Snapshot([active], [stale, Path(target: 2, source: 2)]), PreferredSize);

        Assert.AreEqual(1u, result.Paths[0].Target.Rotation);
        Assert.AreEqual(60u, result.Paths[0].Target.RefreshRate.Numerator);
        Assert.AreEqual(2, result.Paths.Length);
    }

    [TestMethod]
    public void Inconsistent_active_modes_or_preferred_sizes_are_rejected()
    {
        var active = Path(target: 1, source: 1, active: true);
        var snapshot = Snapshot([active], [active, Path(target: 2, source: 2)]);
        Assert.ThrowsException<DisplayDiscoveryException>(() => CcdRecoveryConfigurationBuilder.Build(snapshot, _ => default));
        snapshot.ActiveConfiguration.Modes[0].Id = 99;
        Assert.ThrowsException<DisplayDiscoveryException>(() => CcdRecoveryConfigurationBuilder.Build(snapshot, PreferredSize));
    }

    private static CcdNative.Size2D PreferredSize(CcdNative.PathInfo path) => new() { Width = 1920, Height = 1080 };

    private static CcdNative.PathInfo Path(uint target, uint source, bool active = false) => new()
    {
        Source = new() { Adapter = new() { Low = 1 }, Id = source, ModeIndex = 0 },
        Target = new() { Adapter = new() { Low = 1 }, Id = target, Available = 1, Rotation = 1,
            RefreshRate = new() { Numerator = 60, Denominator = 1 }, ScanLineOrdering = 1 },
        Flags = active ? CcdNative.PathActive : 0
    };

    private static CcdRecoverySnapshot Snapshot(CcdNative.PathInfo[] active, CcdNative.PathInfo[] available)
    {
        var modes = active.OrderBy(path => (path.Flags & CcdNative.PathSupportVirtualMode) != 0
            ? path.Source.ModeIndex >> 16 : path.Source.ModeIndex).Select(path => new CcdNative.ModeInfo
        {
            Type = 1, Id = path.Source.Id, Adapter = path.Source.Adapter,
            Source = new() { Width = 1920, Height = 1080, PixelFormat = 4 }
        }).ToArray();
        return new(active.Length, NativeDisplayRecoveryApi.ConnectedTargets(available.Concat(active)).Length,
            new(active, modes)) { AvailablePaths = available };
    }
}
