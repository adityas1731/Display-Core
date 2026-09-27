using System.Runtime.InteropServices;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Presentation;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Displays;
using DisplayCore.Platform.Windows.Displays;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class WindowsScaleTests
{
    [TestMethod]
    public void Undocumented_packets_and_types_match_proven_runtime_contract()
    {
        Assert.AreEqual(-3, WindowsScaleBackend.GetSourceDpiScaleType);
        Assert.AreEqual(-4, WindowsScaleBackend.SetSourceDpiScaleType);
        Assert.AreEqual(32, Marshal.SizeOf<CcdNative.SourceDpiScaleGet>());
        Assert.AreEqual(24, Marshal.SizeOf<CcdNative.SourceDpiScaleSet>());
    }

    [TestMethod]
    public void Capability_maps_current_recommended_and_reported_boundaries()
    {
        var result = WindowsScaleService.Map(new("route", -2, 0, 4));

        Assert.IsTrue(result.IsSupported);
        Assert.AreEqual((uint)150, result.CurrentPercent);
        Assert.AreEqual((uint)150, result.RecommendedPercent);
        CollectionAssert.AreEqual(new uint[] { 100, 125, 150, 175, 200, 225, 250 },
            result.Options.ToArray());
    }

    [TestMethod]
    public void Capability_supports_non_recommended_current_step()
    {
        var result = WindowsScaleService.Map(new("route", 0, 1, 5));

        Assert.AreEqual((uint)125, result.CurrentPercent);
        Assert.AreEqual((uint)100, result.RecommendedPercent);
    }

    [TestMethod]
    public void Capability_fails_closed_for_missing_or_unmappable_data()
    {
        Assert.IsFalse(WindowsScaleService.Map(null).IsSupported);
        Assert.IsFalse(WindowsScaleService.Map(new("route", -20, 0, 1)).IsSupported);
        Assert.IsFalse(WindowsScaleService.Map(new("route", 0, 3, 2)).IsSupported);
    }

    [TestMethod]
    public void Candidate_accepts_supported_scale_and_reset_is_local()
    {
        var candidate = Candidate(Scale());

        Assert.IsTrue(candidate.SetScale(175));
        Assert.IsTrue(candidate.ScaleIsDirty);
        Assert.IsFalse(candidate.SetScale(110));
        candidate.Reset();

        Assert.AreEqual((uint)150, candidate.ScalePercent);
        Assert.IsFalse(candidate.IsDirty);
    }

    [TestMethod]
    public void Candidate_baseline_advances_for_150_to_100_to_150_in_same_session()
    {
        var candidate = Candidate(Scale());

        Assert.IsTrue(candidate.SetScale(100));
        candidate.PromoteVerified(VerifiedSnapshot(candidate, 100));
        Assert.IsFalse(candidate.IsDirty);
        Assert.AreEqual((uint)100, candidate.BaselineScalePercent);
        Assert.IsTrue(candidate.SetScale(150));
        Assert.IsTrue(candidate.IsDirty);
        candidate.PromoteVerified(VerifiedSnapshot(candidate, 150));

        Assert.IsFalse(candidate.IsDirty);
        Assert.AreEqual((uint)150, candidate.BaselineScalePercent);
    }

    [TestMethod]
    public void Candidate_baseline_advances_for_125_to_100_to_125_in_same_session()
    {
        var candidate = Candidate(Scale(125));

        candidate.SetScale(100);
        candidate.PromoteVerified(VerifiedSnapshot(candidate, 100));
        Assert.IsTrue(candidate.SetScale(125));
        candidate.PromoteVerified(VerifiedSnapshot(candidate, 125));

        Assert.IsFalse(candidate.IsDirty);
        Assert.AreEqual((uint)125, candidate.ScalePercent);
    }

    [TestMethod]
    public void Repeated_scale_promotions_remain_editable_and_display_scoped()
    {
        var first = Candidate(Scale(150));
        var second = Candidate(Scale(125));

        foreach (var value in new uint[] { 100, 150, 100, 175 })
        {
            Assert.IsTrue(first.SetScale(value));
            first.PromoteVerified(VerifiedSnapshot(first, value));
            Assert.IsFalse(first.IsDirty);
        }
        second.SetScale(100);
        second.PromoteVerified(VerifiedSnapshot(second, 100));
        second.SetScale(125);
        second.PromoteVerified(VerifiedSnapshot(second, 125));

        Assert.AreEqual((uint)175, first.BaselineScalePercent);
        Assert.AreEqual((uint)125, second.BaselineScalePercent);
        Assert.AreNotEqual(first.DisplayId, second.DisplayId);
    }

    [TestMethod]
    public void Owned_notification_is_deferred_but_external_notification_refreshes_immediately()
    {
        var gate = new DisplaySettingsNotificationGate();
        gate.Begin();

        Assert.IsFalse(gate.ShouldRefreshNow());
        Assert.IsTrue(gate.Complete());
        Assert.IsTrue(gate.ShouldRefreshNow());
        Assert.IsFalse(gate.Complete());
    }

    [TestMethod]
    public void Promoted_baseline_rejects_wrong_display_identity()
    {
        var candidate = Candidate(Scale());
        var other = Candidate(Scale());

        Assert.ThrowsException<InvalidOperationException>(() =>
            candidate.PromoteVerified(VerifiedSnapshot(other, 100)));
    }

    [TestMethod]
    public async Task Service_applies_and_verifies_exact_scale()
    {
        var id = Id();
        var provider = new StableProvider(id);
        var backend = new FakeBackend(new("native", -2, 0, 4),
            new("native", -2, 0, 4), new("native", -2, 1, 4));
        var service = new WindowsScaleService(provider, backend);
        var capability = await service.GetAsync(id);

        var result = await service.SetAsync(id, capability.RouteToken!, 175);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(1, backend.SetCalls);
        Assert.AreEqual(1, backend.LastRelativeStep);
    }

    [TestMethod]
    public async Task Service_rejects_stale_route_before_setter()
    {
        var id = Id();
        var provider = new StableProvider(id);
        var backend = new FakeBackend(new WindowsScaleNativeProbe("new-route", 0, 0, 3));
        var service = new WindowsScaleService(provider, backend);

        var result = await service.SetAsync(id, "old-route", 125);

        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(result.NativeMutationAttempted);
        Assert.AreEqual(0, backend.SetCalls);
    }

    [TestMethod]
    public async Task Service_rejects_source_or_topology_change_during_verification()
    {
        var id = Id();
        var provider = new ChangingRouteProvider(id);
        var backend = new ConnectionBackend();
        var service = new WindowsScaleService(provider, backend);
        var capability = await service.GetAsync(id);

        var result = await service.SetAsync(id, capability.RouteToken!, 125);

        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.NativeMutationAttempted);
        StringAssert.Contains(string.Join(" ", result.Diagnostics), "route changed");
    }

    [TestMethod]
    public async Task Route_change_between_first_and_second_scale_apply_is_rejected()
    {
        var id = Id();
        var provider = new SwitchableRouteProvider(id);
        var backend = new ConnectionBackend();
        var service = new WindowsScaleService(provider, backend);
        var firstCapability = await service.GetAsync(id);
        var first = await service.SetAsync(id, firstCapability.RouteToken!, 125);
        var refreshed = await service.GetAsync(id);
        provider.SourceId = 9;

        var second = await service.SetAsync(id, refreshed.RouteToken!, 100);

        Assert.IsTrue(first.Succeeded);
        Assert.IsFalse(second.Succeeded);
        Assert.IsFalse(second.NativeMutationAttempted);
        StringAssert.Contains(string.Join(" ", second.Diagnostics), "route changed");
    }

    [TestMethod]
    public async Task Service_reports_setter_failure_without_verification_claim()
    {
        var id = Id();
        var backend = new FakeBackend(new WindowsScaleNativeProbe("route", 0, 0, 3))
            { SetResult = 87 };
        var service = new WindowsScaleService(new StableProvider(id), backend);
        var capability = await service.GetAsync(id);

        var result = await service.SetAsync(id, capability.RouteToken!, 125);

        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.NativeMutationAttempted);
        Assert.IsFalse(result.Verified);
    }

    [TestMethod]
    public async Task Service_reports_verification_mismatch()
    {
        var id = Id();
        var backend = new FakeBackend(new("route", 0, 0, 3), new("route", 0, 0, 3),
            new("route", 0, 0, 3));
        var service = new WindowsScaleService(new StableProvider(id), backend);
        var capability = await service.GetAsync(id);

        var result = await service.SetAsync(id, capability.RouteToken!, 125);

        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(string.Join(" ", result.Diagnostics), "after 125% was requested");
    }

    [TestMethod]
    public async Task Scale_only_transaction_skips_Ccd_and_verifies_scale()
    {
        var events = new List<string>();
        var scale = new FakeScaleService(events,
            new WindowsScaleSetResult(true, true, true, ["verified"]));
        var layout = new RecordingLayout(events);
        var candidate = Candidate(Scale());
        candidate.SetScale(175);
        var transaction = new DisplaySettingsTransactionService(new Modes(), layout, scale);

        var result = await transaction.ApplyAsync(candidate);

        Assert.IsTrue(result.Succeeded);
        CollectionAssert.AreEqual(new[] { "scale:175" }, events);
    }

    [TestMethod]
    public async Task Combined_transaction_orders_mode_then_scale()
    {
        var events = new List<string>();
        var scale = new FakeScaleService(events,
            new WindowsScaleSetResult(true, true, true, ["verified"]));
        var layout = new RecordingLayout(events);
        var candidate = Candidate(Scale());
        candidate.SetResolution(new(1920, 1080));
        candidate.SetOrientation(DisplayOrientation.Portrait);
        candidate.SetScale(175);
        var transaction = new DisplaySettingsTransactionService(new Modes(), layout, scale);

        var result = await transaction.ApplyAsync(candidate);

        Assert.IsTrue(result.Succeeded);
        CollectionAssert.AreEqual(new[] { "layout", "scale:175" }, events);
    }

    [TestMethod]
    public async Task Scale_failure_rolls_back_scale_then_Ccd_in_reverse_order()
    {
        var events = new List<string>();
        var scale = new FakeScaleService(events,
            new(false, true, false, ["mismatch"]),
            new(true, true, true, ["restored"]));
        var layout = new RecordingLayout(events);
        var candidate = Candidate(Scale());
        candidate.SetResolution(new(1920, 1080));
        candidate.SetScale(175);
        var transaction = new DisplaySettingsTransactionService(new Modes(), layout, scale);

        var result = await transaction.ApplyAsync(candidate);

        Assert.AreEqual(ProfileApplyStatus.RolledBack, result.ApplyResult.Status);
        CollectionAssert.AreEqual(new[] { "layout", "scale:175", "scale:150", "layout" }, events);
        Assert.IsTrue(result.ApplyResult.RollbackAttempted);
        Assert.IsTrue(result.ApplyResult.RollbackSucceeded);
    }

    [TestMethod]
    public async Task Confirmation_revert_restores_combined_scale_then_Ccd_baseline()
    {
        var events = new List<string>();
        var scale = new FakeScaleService(events,
            new WindowsScaleSetResult(true, true, true, ["applied"]),
            new WindowsScaleSetResult(true, true, true, ["restored"]));
        var candidate = Candidate(Scale());
        candidate.SetResolution(new(1920, 1080));
        candidate.SetOrientation(DisplayOrientation.PortraitFlipped);
        candidate.SetScale(175);
        var transaction = new DisplaySettingsTransactionService(new Modes(),
            new RecordingLayout(events), scale);

        Assert.IsTrue((await transaction.ApplyAsync(candidate)).Succeeded);
        var restored = await transaction.RevertAsync(candidate);

        Assert.IsTrue(restored.Succeeded);
        CollectionAssert.AreEqual(
            new[] { "layout", "scale:175", "scale:150", "layout" }, events);
    }

    [TestMethod]
    public async Task Failed_scale_rollback_is_reported_honestly()
    {
        var events = new List<string>();
        var scale = new FakeScaleService(events,
            new(false, true, false, ["setter failed"]),
            new(false, true, false, ["restore failed"]));
        var candidate = Candidate(Scale());
        candidate.SetScale(175);
        var transaction = new DisplaySettingsTransactionService(new Modes(),
            new RecordingLayout(events), scale);

        var result = await transaction.ApplyAsync(candidate);

        Assert.AreEqual(ProfileApplyStatus.RollbackFailed, result.ApplyResult.Status);
        Assert.IsFalse(result.ApplyResult.RollbackSucceeded);
    }

    [TestMethod]
    public async Task Failed_second_setter_after_successful_first_apply_rolls_back()
    {
        var events = new List<string>();
        var scale = new FakeScaleService(events,
            new WindowsScaleSetResult(true, true, true, ["first verified"]),
            new WindowsScaleSetResult(false, true, false, ["second setter failed"]),
            new WindowsScaleSetResult(true, true, true, ["second restored"]));
        var candidate = Candidate(Scale());
        var transaction = new DisplaySettingsTransactionService(new Modes(),
            new RecordingLayout(events), scale);
        candidate.SetScale(100);
        var first = await transaction.ApplyAsync(candidate);
        candidate.PromoteVerified(VerifiedSnapshot(candidate, 100));
        candidate.SetScale(150);

        var second = await transaction.ApplyAsync(candidate);

        Assert.IsTrue(first.Succeeded);
        Assert.AreEqual(ProfileApplyStatus.RolledBack, second.ApplyResult.Status);
        CollectionAssert.AreEqual(new[] { "scale:100", "scale:150", "scale:100" }, events);
    }

    [TestMethod]
    public async Task Second_verification_mismatch_after_successful_first_apply_rolls_back()
    {
        var events = new List<string>();
        var scale = new FakeScaleService(events,
            new WindowsScaleSetResult(true, true, true, ["first verified"]),
            new WindowsScaleSetResult(false, true, false, ["verification mismatch"]),
            new WindowsScaleSetResult(true, true, true, ["restored"]));
        var candidate = Candidate(Scale());
        var transaction = new DisplaySettingsTransactionService(new Modes(),
            new RecordingLayout(events), scale);
        candidate.SetScale(100);
        Assert.IsTrue((await transaction.ApplyAsync(candidate)).Succeeded);
        candidate.PromoteVerified(VerifiedSnapshot(candidate, 100));
        candidate.SetScale(150);

        var second = await transaction.ApplyAsync(candidate);

        Assert.AreEqual(ProfileApplyStatus.RolledBack, second.ApplyResult.Status);
        StringAssert.Contains(string.Join(" ", second.ApplyResult.Diagnostics),
            "verification mismatch");
    }

    private static WindowsScaleCapability Scale(uint current = 150) =>
        new(true, current, 150, [100, 125, 150, 175, 200],
            $"route-token-{current}", "source-route");

    private static DisplaySettingsCandidate Candidate(WindowsScaleCapability scale)
    {
        var id = Id();
        var modes = new DisplayModeCatalogResult([
            new(new(2560, 1440), new(60, 1)), new(new(1920, 1080), new(60, 1))]);
        var target = new DisplayLayoutTarget(id, true, true, new(0, 0), new(0, 0),
            new(2560, 1440), new(60, 1), DisplayOrientation.Landscape);
        return new(new(id, new(2560, 1440), new(60, 1), DisplayOrientation.Landscape,
            modes, new(ScalePercent: scale.CurrentPercent), [target], scale));
    }

    private static DisplaySettingsSnapshot VerifiedSnapshot(DisplaySettingsCandidate candidate,
        uint scale)
    {
        var modes = new DisplayModeCatalogResult([
            new(candidate.Resolution, candidate.RefreshRate),
            new(new(1920, 1080), new(60, 1))]);
        var target = new DisplayLayoutTarget(candidate.DisplayId, true, true,
            new(0, 0), new(0, 0), candidate.Resolution, candidate.RefreshRate,
            candidate.Orientation);
        return new(candidate.DisplayId, candidate.Resolution, candidate.RefreshRate,
            candidate.Orientation, modes, new(ScalePercent: scale), [target], Scale(scale));
    }

    private static DisplayIdentity Id() => new(Guid.NewGuid());

    private sealed class Modes : IDisplayModeCatalog
    {
        public Task<DisplayModeCatalogResult> GetModesAsync(DisplayIdentity displayId,
            CancellationToken cancellationToken = default) => Task.FromResult(new DisplayModeCatalogResult([
                new(new(2560, 1440), new(60, 1)), new(new(1920, 1080), new(60, 1))]));
    }

    private sealed class RecordingLayout(List<string> events) : IDisplayLayoutService
    {
        public Task<DisplayLayoutResult> ApplyAsync(DisplayLayoutRequest request,
            CancellationToken cancellationToken = default)
        {
            events.Add("layout");
            return Task.FromResult(new DisplayLayoutResult(new(ProfileApplyStatus.Applied, [],
                NativeMutationAttempted: true, FinalTopologyVerified: true)));
        }
    }

    private sealed class FakeScaleService(List<string> events,
        params WindowsScaleSetResult[] results) : IWindowsScaleService
    {
        private int _index;
        private uint _current = 150;
        public Task<WindowsScaleCapability> GetAsync(DisplayIdentity displayId,
            CancellationToken cancellationToken = default) => Task.FromResult(Scale(_current));
        public Task<WindowsScaleSetResult> SetAsync(DisplayIdentity displayId,
            string expectedRouteToken, uint requestedPercent,
            CancellationToken cancellationToken = default)
        {
            events.Add($"scale:{requestedPercent}");
            var result = results[Math.Min(_index++, results.Length - 1)];
            if (result.Succeeded) _current = requestedPercent;
            return Task.FromResult(result);
        }
    }

    private sealed class FakeBackend(params WindowsScaleNativeProbe[] probes) : IWindowsScaleBackend
    {
        private int _index;
        public int SetCalls { get; private set; }
        public int LastRelativeStep { get; private set; }
        public int SetResult { get; init; }
        public WindowsScaleNativeProbe? Probe(DisplayConnectionEvidence? connection) =>
            probes[Math.Min(_index++, probes.Length - 1)];
        public int Set(DisplayConnectionEvidence? connection, string expectedRouteToken,
            int relativeStep)
        {
            SetCalls++;
            LastRelativeStep = relativeStep;
            return SetResult;
        }
    }

    private sealed class ConnectionBackend : IWindowsScaleBackend
    {
        private int _current;
        public WindowsScaleNativeProbe? Probe(DisplayConnectionEvidence? connection) =>
            new($"source-{connection?.SourceId}", 0, _current, 3);
        public int Set(DisplayConnectionEvidence? connection, string expectedRouteToken,
            int relativeStep)
        {
            _current = relativeStep;
            return 0;
        }
    }

    private sealed class StableProvider(DisplayIdentity id) : IDisplayProvider
    {
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Snapshot(id, 0));
    }

    private sealed class ChangingRouteProvider(DisplayIdentity id) : IDisplayProvider
    {
        private int _call;
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Snapshot(id, _call++ < 2 ? 0u : 1u));
    }

    private sealed class SwitchableRouteProvider(DisplayIdentity id) : IDisplayProvider
    {
        public uint SourceId { get; set; }
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Snapshot(id, SourceId));
    }

    private static DisplaySnapshot Snapshot(DisplayIdentity id, uint sourceId)
    {
        var display = new DetectedDisplay(1, "Display", "device", true, true,
            new(2560, 1440), new(60, 1), new(0, 0), DisplayOrientation.Landscape,
            DisplayConnection.Hdmi, "ABC", "123");
        var identity = new DisplayIdentityResolution(id, IdentityResult.Matched,
            IdentityConfidence.Exact, "test", []);
        var connection = new DisplayConnectionEvidence(DisplayConnection.Hdmi, "device", null,
            "target", @"\\.\DISPLAY1", sourceId, 1, 0) { SourceAdapterId = "source" };
        return new(DateTimeOffset.UtcNow,
            [new DisplayEntry(display, []) { Identity = identity, ConnectionEvidence = connection }], []);
    }
}
