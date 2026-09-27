using DisplayCore.Application.Displays;
using DisplayCore.Application.Presentation;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Displays;
using DisplayCore.Platform.Windows;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class DisplaySettingsTests
{
    [TestMethod]
    public void Windows_actions_use_documented_targets()
    {
        Assert.AreEqual("ms-settings:display", WindowsShell.DisplaySettingsUri.OriginalString);
        Assert.AreEqual("ms-settings:display-advanced",
            WindowsShell.AdvancedDisplaySettingsUri.OriginalString);
        Assert.AreEqual("ms-settings:nightlight", WindowsShell.NightLightSettingsUri.OriginalString);
        Assert.AreEqual("Microsoft.ColorManagement", WindowsShell.ColorManagementCanonicalName);
        Assert.AreEqual("dccw.exe", WindowsShell.DisplayCalibrationExecutable);
    }

    [TestMethod]
    public void Candidate_preserves_exact_rational_refresh_and_filters_by_resolution()
    {
        var candidate = Candidate([
            Mode(1920, 1080, 60000, 1001), Mode(1920, 1080, 120000, 1001),
            Mode(2560, 1440, 179950, 1000, true)]);

        Assert.IsTrue(candidate.SetResolution(new(1920, 1080)));
        CollectionAssert.AreEquivalent(new[] { new RefreshRate(60000, 1001), new RefreshRate(120000, 1001) },
            candidate.RefreshRates.ToArray());
        Assert.AreEqual(new RefreshRate(120000, 1001), candidate.RefreshRate);
    }

    [TestMethod]
    public void Preferred_mode_is_selected_when_resolution_invalidates_refresh()
    {
        var candidate = Candidate([
            Mode(2560, 1440, 179950, 1000), Mode(1920, 1080, 60000, 1001, true),
            Mode(1920, 1080, 120000, 1001)]);

        candidate.SetResolution(new(1920, 1080));

        Assert.AreEqual(new RefreshRate(60000, 1001), candidate.RefreshRate);
    }

    [TestMethod]
    public void Reset_discards_only_local_resolution_refresh_and_orientation()
    {
        var candidate = Candidate([
            Mode(2560, 1440, 179950, 1000), Mode(1920, 1080, 60000, 1001)]);
        candidate.SetResolution(new(1920, 1080));
        candidate.SetOrientation(DisplayOrientation.PortraitFlipped);
        Assert.IsTrue(candidate.IsDirty);

        candidate.Reset();

        Assert.IsFalse(candidate.IsDirty);
        Assert.AreEqual(new DisplayResolution(2560, 1440), candidate.Resolution);
        Assert.AreEqual(DisplayOrientation.Landscape, candidate.Orientation);
    }

    [TestMethod]
    public void Candidate_supports_all_four_orientations()
    {
        foreach (var orientation in new[] { DisplayOrientation.Landscape, DisplayOrientation.Portrait,
                     DisplayOrientation.LandscapeFlipped, DisplayOrientation.PortraitFlipped })
        {
            var candidate = Candidate([Mode(2560, 1440, 179950, 1000)]);
            candidate.SetOrientation(orientation);
            Assert.AreEqual(orientation, candidate.Orientation);
        }
    }

    [TestMethod]
    public void Orientation_change_transposes_logical_resolution_and_reset_restores_baseline()
    {
        var candidate = Candidate([Mode(2560, 1440, 179950, 1000)]);

        Assert.IsTrue(candidate.SetOrientation(DisplayOrientation.Portrait));
        Assert.AreEqual(new DisplayResolution(1440, 2560), candidate.Resolution);
        Assert.IsTrue(candidate.IsDirty);

        candidate.Reset();

        Assert.AreEqual(new DisplayResolution(2560, 1440), candidate.Resolution);
        Assert.AreEqual(DisplayOrientation.Landscape, candidate.Orientation);
        Assert.IsFalse(candidate.IsDirty);
    }

    [TestMethod]
    public void Landscape_portrait_landscape_round_trip_preserves_mode_matching()
    {
        var catalog = new DisplayModeCatalogResult([Mode(2560, 1440, 179950, 1000)]);
        var candidate = Candidate(catalog.Modes);

        candidate.SetOrientation(DisplayOrientation.Portrait);
        Assert.AreEqual(new DisplayResolution(1440, 2560), candidate.Resolution);
        Assert.IsTrue(candidate.IsSupportedBy(catalog));

        candidate.SetOrientation(DisplayOrientation.Landscape);
        Assert.AreEqual(new DisplayResolution(2560, 1440), candidate.Resolution);
        Assert.IsTrue(candidate.IsSupportedBy(catalog));
        Assert.IsFalse(candidate.IsDirty);
    }

    [TestMethod]
    public void Flipped_rotations_normalize_resolution_without_losing_mode_match()
    {
        var catalog = new DisplayModeCatalogResult([Mode(2560, 1440, 179950, 1000)]);
        var candidate = Candidate(catalog.Modes);

        candidate.SetOrientation(DisplayOrientation.LandscapeFlipped);
        Assert.AreEqual(new DisplayResolution(2560, 1440), candidate.Resolution);
        Assert.IsTrue(candidate.IsSupportedBy(catalog));

        candidate.SetOrientation(DisplayOrientation.PortraitFlipped);
        Assert.AreEqual(new DisplayResolution(1440, 2560), candidate.Resolution);
        Assert.IsTrue(candidate.IsSupportedBy(catalog));

        candidate.SetOrientation(DisplayOrientation.LandscapeFlipped);
        Assert.AreEqual(new DisplayResolution(2560, 1440), candidate.Resolution);
        Assert.IsTrue(candidate.IsSupportedBy(catalog));
    }

    [TestMethod]
    public void Equivalent_authoritative_snapshot_preserves_dirty_candidate()
    {
        var modes = new DisplayModeCatalogResult([Mode(2560, 1440, 179950, 1000)]);
        var id = Id();
        var snapshot = new DisplaySettingsSnapshot(id, new(2560, 1440), new(179950, 1000),
            DisplayOrientation.Landscape, modes, new(), [Target(id, true, 0)]);
        var candidate = new DisplaySettingsCandidate(snapshot);
        candidate.SetOrientation(DisplayOrientation.Portrait);

        Assert.IsTrue(candidate.HasAuthoritativeBaseline(snapshot));
        Assert.IsTrue(candidate.IsDirty);
    }

    [TestMethod]
    public void Changed_authoritative_snapshot_invalidates_candidate_baseline()
    {
        var modes = new DisplayModeCatalogResult([Mode(2560, 1440, 179950, 1000)]);
        var id = Id();
        var snapshot = new DisplaySettingsSnapshot(id, new(2560, 1440), new(179950, 1000),
            DisplayOrientation.Landscape, modes, new(), [Target(id, true, 0)]);
        var candidate = new DisplaySettingsCandidate(snapshot);
        var changed = snapshot with { Orientation = DisplayOrientation.LandscapeFlipped };

        Assert.IsFalse(candidate.HasAuthoritativeBaseline(changed));
    }

    [TestMethod]
    public void Topology_change_is_part_of_settings_relevant_fingerprint()
    {
        var modes = new DisplayModeCatalogResult([Mode(2560, 1440, 179950, 1000)]);
        var id = Id();
        var snapshot = new DisplaySettingsSnapshot(id, new(2560, 1440), new(179950, 1000),
            DisplayOrientation.Landscape, modes, new(), [Target(id, true, 0)]);
        var candidate = new DisplaySettingsCandidate(snapshot);
        var changed = snapshot with
        {
            BaselineTopology = [Target(id, true, 100)]
        };

        Assert.IsFalse(candidate.HasAuthoritativeBaseline(changed));
    }

    [TestMethod]
    public void Reset_uses_latest_verified_baseline_instead_of_original_session_values()
    {
        var modes = new DisplayModeCatalogResult([
            Mode(2560, 1440, 179950, 1000), Mode(1920, 1080, 60, 1)]);
        var id = Id();
        var original = new DisplaySettingsSnapshot(id, new(2560, 1440), new(179950, 1000),
            DisplayOrientation.Landscape, modes, new(), [Target(id, true, 0)]);
        var candidate = new DisplaySettingsCandidate(original);
        var verified = original with
        {
            Resolution = new(1440, 2560),
            Orientation = DisplayOrientation.Portrait
        };
        candidate.PromoteVerified(verified);
        candidate.SetOrientation(DisplayOrientation.Landscape);

        candidate.Reset();

        Assert.AreEqual(new DisplayResolution(1440, 2560), candidate.Resolution);
        Assert.AreEqual(DisplayOrientation.Portrait, candidate.Orientation);
        Assert.IsFalse(candidate.IsDirty);
    }

    [TestMethod]
    public void Request_changes_only_selected_display_and_preserves_complete_topology()
    {
        var first = Id(); var second = Id();
        var modes = new DisplayModeCatalogResult([
            Mode(2560, 1440, 179950, 1000), Mode(1920, 1080, 60000, 1001)]);
        var baseline = new[] { Target(first, true, 0), Target(second, false, 2560) };
        var candidate = new DisplaySettingsCandidate(new(first, new(2560, 1440),
            new(179950, 1000), DisplayOrientation.Landscape, modes, new(), baseline));
        candidate.SetResolution(new(1920, 1080));
        candidate.SetOrientation(DisplayOrientation.Portrait);

        var request = candidate.CreateRequest();

        Assert.AreEqual(2, request.Displays.Count);
        var changed = request.Displays.Single(item => item.DisplayId == first);
        var unchanged = request.Displays.Single(item => item.DisplayId == second);
        Assert.AreEqual(new DisplayResolution(1080, 1920), changed.EffectiveResolution);
        Assert.AreEqual(DisplayOrientation.Portrait, changed.EffectiveOrientation);
        Assert.AreEqual(unchanged.Resolution, unchanged.EffectiveResolution);
        Assert.AreEqual(new DesktopPosition(1080, 0), unchanged.RequestedPosition);
    }

    [TestMethod]
    public void Resolution_change_reflows_adjacent_displays_and_keeps_topology_contiguous()
    {
        var first = Id(); var middle = Id(); var last = Id();
        var modes = new DisplayModeCatalogResult([
            Mode(1920, 1080, 60, 1), Mode(1280, 720, 60, 1)]);
        var baseline = new[]
        {
            new DisplayLayoutTarget(first, true, true, new(0, 0), new(0, 0),
                new(1920, 1080), new(60, 1), DisplayOrientation.Landscape),
            new DisplayLayoutTarget(middle, false, false, new(1920, 0), new(1920, 0),
                new(1920, 1080), new(60, 1), DisplayOrientation.Landscape),
            new DisplayLayoutTarget(last, false, false, new(3840, 0), new(3840, 0),
                new(1920, 1080), new(60, 1), DisplayOrientation.Landscape)
        };
        var candidate = new DisplaySettingsCandidate(new(middle, new(1920, 1080), new(60, 1),
            DisplayOrientation.Landscape, modes, new(), baseline));

        candidate.SetResolution(new(1280, 720));
        var request = candidate.CreateRequest();

        Assert.AreEqual(new DesktopPosition(3200, 0),
            request.Displays.Single(item => item.DisplayId == last).RequestedPosition);
        Assert.IsFalse(DisplayLayoutGeometry.HasOverlaps(request.Displays.Select(item =>
        {
            var size = DisplayLayoutGeometry.LogicalSize(item.EffectiveResolution,
                item.EffectiveOrientation);
            return new DisplayLayoutRectangle(item.DisplayId, item.RequestedPosition.X,
                item.RequestedPosition.Y, size.Width, size.Height);
        })));
    }

    [TestMethod]
    public void Safety_revert_validates_provisional_reflow_and_requests_verified_baseline()
    {
        var first = Id(); var second = Id();
        var modes = new DisplayModeCatalogResult([
            Mode(1920, 1080, 60, 1), Mode(1280, 720, 60, 1)]);
        var baseline = new[]
        {
            new DisplayLayoutTarget(first, true, true, new(0, 0), new(0, 0),
                new(1920, 1080), new(60, 1), DisplayOrientation.Landscape),
            new DisplayLayoutTarget(second, false, false, new(1920, 0), new(1920, 0),
                new(1920, 1080), new(60, 1), DisplayOrientation.Landscape)
        };
        var candidate = new DisplaySettingsCandidate(new(first, new(1920, 1080), new(60, 1),
            DisplayOrientation.Landscape, modes, new(), baseline));
        candidate.SetResolution(new(1280, 720));

        var request = candidate.CreateRevertRequest();
        var selected = request.Displays.Single(item => item.DisplayId == first);
        var neighbor = request.Displays.Single(item => item.DisplayId == second);

        Assert.AreEqual(new DisplayResolution(1280, 720), selected.Resolution);
        Assert.AreEqual(new DisplayResolution(1920, 1080), selected.EffectiveResolution);
        Assert.AreEqual(new DesktopPosition(1280, 0), neighbor.OriginalPosition);
        Assert.AreEqual(new DesktopPosition(1920, 0), neighbor.RequestedPosition);
    }

    [TestMethod]
    public void Safety_revert_uses_verified_Windows_topology_instead_of_predicted_candidate_state()
    {
        var first = Id(); var second = Id();
        var modes = new DisplayModeCatalogResult([
            Mode(1920, 1080, 60, 1), Mode(1280, 720, 60, 1)]);
        var baseline = new[]
        {
            new DisplayLayoutTarget(first, true, true, new(0, 0), new(0, 0),
                new(1920, 1080), new(60, 1), DisplayOrientation.Landscape),
            new DisplayLayoutTarget(second, false, false, new(1920, 0), new(1920, 0),
                new(1920, 1080), new(60, 1), DisplayOrientation.Landscape)
        };
        var candidate = new DisplaySettingsCandidate(new(first, new(1920, 1080), new(60, 1),
            DisplayOrientation.Landscape, modes, new(), baseline));
        candidate.SetResolution(new(1280, 720));
        var windowsCanonical = new[]
        {
            new DisplayLayoutTarget(first, true, true, new(0, 0), new(0, 0),
                new(1280, 720), new(60000, 1001), DisplayOrientation.Landscape),
            new DisplayLayoutTarget(second, false, false, new(1288, 0), new(1288, 0),
                new(1920, 1080), new(60, 1), DisplayOrientation.Landscape)
        };
        candidate.CaptureVerifiedProvisional(new(first, new(1280, 720), new(60000, 1001),
            DisplayOrientation.Landscape, modes, new(), windowsCanonical));

        var request = candidate.CreateRevertRequest();

        var selected = request.Displays.Single(item => item.DisplayId == first);
        var neighbor = request.Displays.Single(item => item.DisplayId == second);
        Assert.AreEqual(new RefreshRate(60000, 1001), selected.RefreshRate);
        Assert.AreEqual(new DesktopPosition(1288, 0), neighbor.OriginalPosition);
        Assert.AreEqual(new DisplayResolution(1920, 1080), selected.EffectiveResolution);
        Assert.AreEqual(new DesktopPosition(1920, 0), neighbor.RequestedPosition);
    }

    [TestMethod]
    public async Task Safety_revert_transaction_accepts_the_captured_Windows_canonical_state()
    {
        var id = Id();
        var modes = new DisplayModeCatalogResult([
            Mode(2560, 1600, 240, 1), Mode(1600, 2560, 240000, 1001)]);
        var baselineTarget = new DisplayLayoutTarget(id, true, true, new(0, 0), new(0, 0),
            new(2560, 1600), new(240, 1), DisplayOrientation.Landscape);
        var candidate = new DisplaySettingsCandidate(new(id, new(2560, 1600), new(240, 1),
            DisplayOrientation.Landscape, modes, new(), [baselineTarget]));
        candidate.SetOrientation(DisplayOrientation.Portrait);
        var canonicalTarget = new DisplayLayoutTarget(id, true, true, new(0, 0), new(0, 0),
            new(1600, 2560), new(240000, 1001), DisplayOrientation.Portrait);
        var canonical = new DisplaySettingsSnapshot(id, new(1600, 2560), new(240000, 1001),
            DisplayOrientation.Portrait, modes, new(), [canonicalTarget]);
        candidate.CaptureVerifiedProvisional(canonical);
        var layout = new CanonicalStateLayoutService(canonical);
        var transaction = new DisplaySettingsTransactionService(new FakeModeCatalog(modes.Modes), layout);

        var result = await transaction.RevertAsync(candidate);

        Assert.IsTrue(result.Succeeded);
        Assert.IsTrue(layout.NativeMutationAttempted);
    }

    [TestMethod]
    public async Task Transaction_rejects_mode_that_became_unsupported_without_native_apply()
    {
        var candidate = Candidate([
            Mode(2560, 1440, 179950, 1000), Mode(1920, 1080, 60000, 1001)]);
        candidate.SetResolution(new(1920, 1080));
        var layout = new FakeLayoutService();
        var transaction = new DisplaySettingsTransactionService(
            new FakeModeCatalog([Mode(2560, 1440, 179950, 1000)]), layout);

        var result = await transaction.ApplyAsync(candidate);

        Assert.AreEqual(ProfileApplyStatus.FailedBeforeMutation, result.ApplyResult.Status);
        Assert.IsFalse(result.ApplyResult.NativeMutationAttempted);
        Assert.IsNull(layout.Request);
    }

    [TestMethod]
    public async Task Transaction_forwards_supported_candidate_to_safe_layout_service()
    {
        var modes = new[] { Mode(2560, 1440, 179950, 1000), Mode(1920, 1080, 60000, 1001) };
        var candidate = Candidate(modes);
        candidate.SetResolution(new(1920, 1080));
        var layout = new FakeLayoutService();
        var transaction = new DisplaySettingsTransactionService(new FakeModeCatalog(modes), layout);

        var result = await transaction.ApplyAsync(candidate);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(new DisplayResolution(1920, 1080), layout.Request!.Displays[0].EffectiveResolution);
    }

    [TestMethod]
    public async Task Safety_revert_restores_complete_pre_apply_mode_baseline()
    {
        var modes = new[]
        {
            Mode(2560, 1440, 60, 1), Mode(1920, 1080, 120, 1)
        };
        var id = Id();
        var baseline = new[]
        {
            new DisplayLayoutTarget(id, true, true, new(0, 0), new(0, 0),
                new(2560, 1440), new(60, 1), DisplayOrientation.Landscape)
        };
        var candidate = new DisplaySettingsCandidate(new(id, new(2560, 1440), new(60, 1),
            DisplayOrientation.Landscape, new(modes), new(), baseline));
        candidate.SetResolution(new(1920, 1080));
        candidate.SetRefreshRate(new(120, 1));
        candidate.SetOrientation(DisplayOrientation.PortraitFlipped);
        var layout = new FakeLayoutService();
        var transaction = new DisplaySettingsTransactionService(new FakeModeCatalog(modes), layout);

        var result = await transaction.RevertAsync(candidate);

        Assert.IsTrue(result.Succeeded);
        var restored = layout.Request!.Displays.Single();
        Assert.AreEqual(new DisplayResolution(1080, 1920), restored.Resolution);
        Assert.AreEqual(new RefreshRate(120, 1), restored.RefreshRate);
        Assert.AreEqual(DisplayOrientation.PortraitFlipped, restored.Orientation);
        Assert.AreEqual(new DisplayResolution(2560, 1440), restored.EffectiveResolution);
        Assert.AreEqual(new RefreshRate(60, 1), restored.EffectiveRefreshRate);
        Assert.AreEqual(DisplayOrientation.Landscape, restored.EffectiveOrientation);
    }

    [TestMethod]
    public async Task Orientation_safety_revert_restores_landscape_baseline()
    {
        var candidate = Candidate([Mode(2560, 1440, 179950, 1000)]);
        candidate.SetOrientation(DisplayOrientation.Portrait);

        var restored = await RevertTargetAsync(candidate);

        Assert.AreEqual(DisplayOrientation.Landscape, restored.EffectiveOrientation);
        Assert.AreEqual(new DisplayResolution(2560, 1440), restored.EffectiveResolution);
    }

    [TestMethod]
    public async Task Resolution_safety_revert_restores_original_resolution()
    {
        var candidate = Candidate([
            Mode(2560, 1440, 179950, 1000), Mode(1920, 1080, 60000, 1001)]);
        candidate.SetResolution(new(1920, 1080));

        var restored = await RevertTargetAsync(candidate);

        Assert.AreEqual(new DisplayResolution(2560, 1440), restored.EffectiveResolution);
    }

    [TestMethod]
    public async Task Refresh_safety_revert_restores_original_refresh_rate()
    {
        var candidate = Candidate([
            Mode(2560, 1440, 179950, 1000), Mode(2560, 1440, 60000, 1000)]);
        candidate.SetRefreshRate(new(60000, 1000));

        var restored = await RevertTargetAsync(candidate);

        Assert.AreEqual(new RefreshRate(179950, 1000), restored.EffectiveRefreshRate);
    }

    [TestMethod]
    public async Task Settings_service_rediscovery_returns_new_baseline_and_path_state()
    {
        var id = Id();
        var provider = new ChangingProvider(id);
        var service = new DisplaySettingsService(provider,
            new FakeModeCatalog([Mode(1920, 1080, 60, 1)]),
            new FakeAdvanced(new(AdapterName: "GPU", Connector: "HDMI")));

        var first = await service.GetAsync(id);
        var second = await service.GetAsync(id);

        Assert.AreNotEqual(first.BaselineTopology[0].OriginalPosition,
            second.BaselineTopology[0].OriginalPosition);
        Assert.AreEqual("GPU", second.Advanced.AdapterName);
        Assert.AreEqual("HDMI", second.Advanced.Connector);
    }

    [TestMethod]
    public void Unavailable_advanced_values_remain_absent_instead_of_being_invented()
    {
        var information = new DisplayAdvancedInfo(DesktopResolution: new(1920, 1080));

        Assert.IsNull(information.ScalePercent);
        Assert.IsNull(information.ActiveSignalResolution);
        Assert.IsNull(information.AdapterName);
        Assert.IsNull(information.ColorSpace);
        Assert.AreEqual(new DisplayResolution(1920, 1080), information.DesktopResolution);
    }

    private static DisplaySettingsCandidate Candidate(IReadOnlyList<DisplayModeOption> modes)
    {
        var id = Id();
        return new(new(id, new(2560, 1440), new(179950, 1000), DisplayOrientation.Landscape,
            new(modes), new(), [Target(id, true, 0)]));
    }

    private static DisplayModeOption Mode(uint width, uint height, uint numerator, uint denominator,
        bool preferred = false) => new(new(width, height), new(numerator, denominator), preferred);
    private static DisplayIdentity Id() => new(Guid.NewGuid());
    private static DisplayLayoutTarget Target(DisplayIdentity id, bool primary, int x) =>
        new(id, primary, primary, new(x, 0), new(x, 0), new(2560, 1440),
            new(179950, 1000), DisplayOrientation.Landscape);
    private static async Task<DisplayLayoutTarget> RevertTargetAsync(
        DisplaySettingsCandidate candidate)
    {
        var layout = new FakeLayoutService();
        var transaction = new DisplaySettingsTransactionService(
            new FakeModeCatalog(candidate.Resolutions.SelectMany(resolution =>
                candidate.RefreshRates.Select(refresh => new DisplayModeOption(resolution, refresh)))
                .ToArray()), layout);
        var result = await transaction.RevertAsync(candidate);
        Assert.IsTrue(result.Succeeded);
        return layout.Request!.Displays.Single(item => item.DisplayId == candidate.DisplayId);
    }
    private sealed class FakeModeCatalog(IReadOnlyList<DisplayModeOption> modes) : IDisplayModeCatalog
    {
        public Task<DisplayModeCatalogResult> GetModesAsync(DisplayIdentity displayId,
            CancellationToken cancellationToken = default) => Task.FromResult(new DisplayModeCatalogResult(modes));
    }

    private sealed class FakeAdvanced(DisplayAdvancedInfo information) : IDisplayAdvancedInfoProvider
    {
        public Task<DisplayAdvancedInfo> GetInfoAsync(DisplayIdentity displayId,
            CancellationToken cancellationToken = default) => Task.FromResult(information);
    }

    private sealed class FakeLayoutService : IDisplayLayoutService
    {
        public DisplayLayoutRequest? Request { get; private set; }
        public Task<DisplayLayoutResult> ApplyAsync(DisplayLayoutRequest request,
            CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(new DisplayLayoutResult(new(ProfileApplyStatus.Applied, [],
                NativeMutationAttempted: true, FinalTopologyVerified: true)));
        }
    }

    private sealed class CanonicalStateLayoutService(DisplaySettingsSnapshot current)
        : IDisplayLayoutService
    {
        public bool NativeMutationAttempted { get; private set; }

        public Task<DisplayLayoutResult> ApplyAsync(DisplayLayoutRequest request,
            CancellationToken cancellationToken = default)
        {
            var matches = request.Displays.Count == current.BaselineTopology.Count
                && request.Displays.All(target => current.BaselineTopology.Any(actual =>
                    actual.DisplayId == target.DisplayId
                    && actual.OriginalPrimary == target.OriginalPrimary
                    && actual.OriginalPosition == target.OriginalPosition
                    && actual.Resolution == target.Resolution
                    && actual.RefreshRate == target.RefreshRate
                    && actual.Orientation == target.Orientation));
            NativeMutationAttempted = matches;
            return Task.FromResult(new DisplayLayoutResult(new(
                matches ? ProfileApplyStatus.Applied : ProfileApplyStatus.FailedBeforeMutation,
                matches ? [] : ["The expected provisional state did not match Windows."],
                NativeMutationAttempted: matches, FinalTopologyVerified: matches)));
        }
    }

    private sealed class ChangingProvider(DisplayIdentity id) : IDisplayProvider
    {
        private int _call;
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
        {
            var x = _call++ * 10;
            var display = new DetectedDisplay(1, "Display", "path", true, true,
                new(1920, 1080), new(60, 1), new(x, 0), DisplayOrientation.Landscape,
                DisplayConnection.Hdmi, "ABC", "123");
            var identity = new DisplayIdentityResolution(id, IdentityResult.Matched,
                IdentityConfidence.Exact, "test", []);
            return Task.FromResult(new DisplaySnapshot(DateTimeOffset.UtcNow,
                [new DisplayEntry(display, []) { Identity = identity }], []));
        }
    }

}
