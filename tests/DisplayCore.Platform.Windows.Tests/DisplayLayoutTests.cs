using DisplayCore.Application.Displays;
using DisplayCore.Application.Presentation;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class DisplayLayoutTests
{
    [TestMethod]
    public void Pointer_press_and_movement_starts_local_drag_after_threshold()
    {
        var id = Id();
        var drag = new DisplayLayoutDragSession();
        drag.Begin(id, new(-1920, 0), 100, 100);

        Assert.IsFalse(drag.TryMove(101, 101, .1, out _, out _));
        Assert.IsTrue(drag.TryMove(120, 110, .1, out var movedId, out var position));
        Assert.AreEqual(id, movedId);
        Assert.AreEqual(new DesktopPosition(-1720, 100), position);
    }

    [TestMethod]
    public void Click_without_pointer_movement_selects_only_and_does_not_dirty_layout()
    {
        var first = Id(); var second = Id();
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Entry(first, 0, 0, primary: true), Entry(second, 1920, 0)));
        var drag = new DisplayLayoutDragSession();
        model.Select(second);
        drag.Begin(second, new(1920, 0), 50, 50);

        Assert.IsTrue(drag.End(out var endedId, out _, out var moved));
        Assert.AreEqual(second, endedId);
        Assert.IsFalse(moved);
        Assert.AreEqual(second, model.SelectedIdentity);
        Assert.IsFalse(model.HasPendingChanges);
    }

    [TestMethod]
    public void Successful_drag_marks_dirty_and_reset_clears_candidate()
    {
        var first = Id(); var second = Id();
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Entry(first, 0, 0, primary: true), Entry(second, 1920, 0)));

        model.MovePending(second, new(1920, 100));

        Assert.IsTrue(model.HasPendingChanges);
        Assert.IsTrue(model.CanApplyPendingLayout);
        Assert.IsTrue(model.CancelPending());
        Assert.IsFalse(model.HasPendingChanges);
        Assert.AreEqual(new DesktopPosition(1920, 0),
            model.Displays.Single(display => display.Identity == second).Position);
    }

    [TestMethod]
    public void Invalid_drop_restores_last_valid_position()
    {
        var first = Id(); var second = Id();
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Entry(first, 0, 0, primary: true), Entry(second, 1920, 0)));
        var previous = model.Displays.Single(display => display.Identity == second).Position;
        model.MovePending(second, new(1000, 0));

        Assert.IsFalse(model.CompletePendingMove(second, previous));
        Assert.AreEqual(previous, model.Displays.Single(display => display.Identity == second).Position);
        Assert.IsFalse(model.HasPendingChanges);
    }

    [TestMethod]
    public void Disconnected_preview_remains_local_but_cannot_be_applied()
    {
        var first = Id(); var second = Id();
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Entry(first, 0, 0, primary: true), Entry(second, 1920, 0)));

        model.MovePending(second, new(5000, -700));

        Assert.IsFalse(model.IsPendingLayoutValid);
        Assert.IsFalse(model.CanApplyPendingLayout);
        Assert.AreEqual(new DesktopPosition(5000, -700),
            model.Displays.Single(display => display.Identity == second).Position);
    }

    [TestMethod]
    public void Geometry_accepts_horizontal_vertical_negative_portrait_and_three_display_layouts()
    {
        var a = Id(); var b = Id(); var c = Id();
        Assert.IsTrue(DisplayLayoutGeometry.IsContiguous([
            new(a, -1920, 0, 1920, 1080), new(b, 0, 0, 2560, 1440)]));
        Assert.IsTrue(DisplayLayoutGeometry.IsContiguous([
            new(a, 0, -1080, 1920, 1080), new(b, 0, 0, 1920, 1080)]));
        Assert.IsTrue(DisplayLayoutGeometry.IsContiguous([
            new(a, 0, 0, 1920, 1080), new(b, 0, 1080, 1920, 1080)]));
        Assert.IsTrue(DisplayLayoutGeometry.IsContiguous([
            new(a, -1080, 0, 1080, 1920), new(b, 0, 0, 2560, 1440),
            new(c, 2560, 0, 1920, 1080)]));
        Assert.AreEqual((1080, 1920), DisplayLayoutGeometry.LogicalSize(
            new(1920, 1080), DisplayOrientation.Portrait));
    }

    [TestMethod]
    public void Ui_delta_round_trips_to_signed_native_desktop_coordinates()
    {
        var position = DisplayLayoutGeometry.ApplyUiDelta(new(-1920, -300), 96, -54, .05);
        Assert.AreEqual(new DesktopPosition(0, -1380), position);
        Assert.AreEqual(new DesktopPosition(-1920, -300),
            DisplayLayoutGeometry.ApplyUiDelta(position, -96, 54, .05));
    }

    [TestMethod]
    public void Normalized_canvas_scale_is_converted_to_native_desktop_pixel_scale()
    {
        var first = Id(); var second = Id();
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Entry(first, -1920, 0, primary: true), Entry(second, 0, 0)));
        var normalizedUiUnit = 800d;
        var uiPerDesktopPixel = normalizedUiUnit / model.DesktopExtent();

        Assert.AreEqual(3840d, model.DesktopExtent());
        Assert.AreEqual(new DesktopPosition(-1824, 0),
            DisplayLayoutGeometry.ApplyUiDelta(new(-1920, 0), 20, 0, uiPerDesktopPixel));
    }

    [TestMethod]
    public void Viewport_recenters_negative_and_reordered_native_topologies_without_mutation()
    {
        var left = Id(); var right = Id();
        var before = new[]
        {
            new DisplayLayoutRectangle(left, -1920, 0, 1920, 1080),
            new DisplayLayoutRectangle(right, 0, 0, 1920, 1080)
        };
        var after = new[]
        {
            new DisplayLayoutRectangle(left, 1920, 0, 1920, 1080),
            new DisplayLayoutRectangle(right, 0, 0, 1920, 1080)
        };

        var first = DisplayTopologyViewportTransform.Create(before, 1000, 400, 28);
        var second = DisplayTopologyViewportTransform.Create(after, 1000, 400, 28);

        Assert.AreEqual(28, first.ToPreview(new(-1920, 0)).X, .001);
        Assert.AreEqual(28, second.ToPreview(new(0, 0)).X, .001);
        Assert.AreEqual(-1920, before[0].X);
        Assert.AreEqual(1920, after[0].X);
    }

    [TestMethod]
    public void Viewport_expands_in_every_direction_and_keeps_full_topology_inside_margin()
    {
        var a = Id(); var b = Id(); var c = Id();
        var topology = new[]
        {
            new DisplayLayoutRectangle(a, -1920, -1080, 1920, 1080),
            new DisplayLayoutRectangle(b, 0, 0, 1920, 1080),
            new DisplayLayoutRectangle(c, 1920, 1080, 1920, 1080)
        };

        var viewport = DisplayTopologyViewportTransform.Create(topology, 1200, 700, 28, .2);
        foreach (var display in topology)
        {
            var topLeft = viewport.ToPreview(new(display.X, display.Y));
            Assert.IsTrue(topLeft.X >= 28 - .001);
            Assert.IsTrue(topLeft.Y >= 28 - .001);
            Assert.IsTrue(topLeft.X + display.Width * viewport.Scale <= 1200 - 28 + .001);
            Assert.IsTrue(topLeft.Y + display.Height * viewport.Scale <= 700 - 28 + .001);
        }
    }

    [TestMethod]
    public void Viewport_translation_does_not_change_pointer_to_native_mapping_or_snapping()
    {
        var moving = Id(); var anchor = Id();
        var origin = new DesktopPosition(-1920, 0);
        var expected = DisplayLayoutGeometry.ApplyUiDelta(origin, 768, 0, .2);
        var before = DisplayTopologyViewportTransform.Create(
            [new(moving, -1920, 0, 1920, 1080), new(anchor, 0, 0, 1920, 1080)],
            1000, 400, 28, .2);
        var after = DisplayTopologyViewportTransform.Create(
            [new(moving, expected.X, expected.Y, 1920, 1080), new(anchor, 0, 0, 1920, 1080)],
            1000, 400, 28, .2);

        Assert.AreEqual(new DesktopPosition(1920, 0), expected);
        Assert.AreNotEqual(before.OriginX, after.OriginX);
        Assert.AreEqual(new DesktopPosition(1920, 0), DisplayLayoutGeometry.Snap(
            new(moving, 1914, 0, 1920, 1080), [new(anchor, 0, 0, 1920, 1080)], 14));
    }

    [TestMethod]
    public void Preferred_drag_scale_is_kept_until_expanded_topology_requires_fit()
    {
        var a = Id(); var b = Id(); var c = Id();
        var twoDisplays = DisplayTopologyViewportTransform.Create(
            [new(a, 0, 0, 1920, 1080), new(b, 1920, 0, 1920, 1080)],
            1400, 600, 28, .2);
        var threeDisplays = DisplayTopologyViewportTransform.Create(
            [new(a, 0, 0, 1920, 1080), new(b, 1920, 0, 1920, 1080),
             new(c, 3840, 0, 1920, 1080)], 1400, 600, 28, .2);

        Assert.AreEqual(.2, twoDisplays.Scale, .000001);
        Assert.AreEqual(.2, threeDisplays.Scale, .000001);
    }

    [TestMethod]
    public void Three_display_reorder_has_no_original_viewport_clamp_and_remains_fully_visible()
    {
        var left = Id(); var center = Id(); var moving = Id();
        var candidate = new[]
        {
            new DisplayLayoutRectangle(left, 0, 0, 1920, 1080),
            new DisplayLayoutRectangle(center, 1920, 0, 1920, 1080),
            new DisplayLayoutRectangle(moving, 3840, 0, 1920, 1080)
        };

        var viewport = DisplayTopologyViewportTransform.Create(candidate, 1200, 500, 28, .18);
        var movingTopLeft = viewport.ToPreview(new(3840, 0));

        Assert.AreEqual(3840, candidate[2].X); // Candidate is never clamped to the old preview edge.
        Assert.IsTrue(movingTopLeft.X + 1920 * viewport.Scale <= 1200 - 28 + .001);
        Assert.IsTrue(viewport.ToPreview(new(0, 0)).X >= 28 - .001);
    }

    [TestMethod]
    public void Reflow_moves_middle_display_to_far_left_and_compacts_neighbours()
    {
        var one = Id(); var two = Id(); var three = Id();
        var baseline = new[] { new DisplayLayoutRectangle(one, 0, 0, 1920, 1080),
            new(two, 1920, 0, 1920, 1080), new(three, 3840, 0, 1920, 1080) };

        Assert.IsTrue(DisplayLayoutGeometry.TryReflowInsertion(two, new(1920, 0),
            new(-1920, 0), baseline, out var result));
        Assert.AreEqual(new DesktopPosition(0, 0), result[two]);
        Assert.AreEqual(new DesktopPosition(1920, 0), result[one]);
        Assert.AreEqual(new DesktopPosition(3840, 0), result[three]);
    }

    [TestMethod]
    public void Reflow_moves_middle_display_to_far_right_and_compacts_neighbours()
    {
        var one = Id(); var two = Id(); var three = Id();
        var baseline = new[] { new DisplayLayoutRectangle(one, -1920, 0, 1920, 1080),
            new(two, 0, 0, 1920, 1080), new(three, 1920, 0, 1920, 1080) };

        Assert.IsTrue(DisplayLayoutGeometry.TryReflowInsertion(two, new(0, 0),
            new(3840, 0), baseline, out var result));
        Assert.AreEqual(new DesktopPosition(-1920, 0), result[one]);
        Assert.AreEqual(new DesktopPosition(0, 0), result[three]);
        Assert.AreEqual(new DesktopPosition(1920, 0), result[two]);
    }

    [TestMethod]
    public void Reflow_is_identity_based_and_does_not_depend_on_primary_display()
    {
        var primary = Id(); var middle = Id(); var end = Id();
        var baseline = new[] { new DisplayLayoutRectangle(primary, 0, 0, 1920, 1080),
            new(middle, 1920, 0, 1920, 1080), new(end, 3840, 0, 1920, 1080) };

        Assert.IsTrue(DisplayLayoutGeometry.TryReflowInsertion(primary, new(0, 0),
            new(5760, 0), baseline, out var first));
        Assert.AreEqual(new DesktopPosition(3840, 0), first[primary]);
        Assert.IsTrue(DisplayLayoutGeometry.TryReflowInsertion(end, new(3840, 0),
            new(-1920, 0), baseline, out var second));
        Assert.AreEqual(new DesktopPosition(0, 0), second[end]);
    }

    [TestMethod]
    public void Reflow_supports_vertical_and_mixed_orientation_topologies()
    {
        var landscape = Id(); var portrait = Id(); var bottom = Id();
        var vertical = new[] { new DisplayLayoutRectangle(landscape, -400, -1080, 1920, 1080),
            new(portrait, 0, 0, 1080, 1920), new(bottom, 0, 1920, 1920, 1080) };

        Assert.IsTrue(DisplayLayoutGeometry.TryReflowInsertion(bottom, new(0, 1920),
            new(0, -3000), vertical, out var result));
        Assert.AreEqual(new DesktopPosition(0, -1080), result[bottom]);
        Assert.AreEqual(new DesktopPosition(-400, 0), result[landscape]);
        Assert.AreEqual(new DesktopPosition(0, 1080), result[portrait]);
        Assert.IsTrue(DisplayLayoutGeometry.IsContiguous(vertical.Select(item => item with
        {
            X = result[item.DisplayId].X,
            Y = result[item.DisplayId].Y
        })));
    }

    [TestMethod]
    public void Geometry_rejects_overlap_and_disconnected_islands()
    {
        var a = Id(); var b = Id();
        Assert.IsTrue(DisplayLayoutGeometry.HasOverlaps([
            new(a, 0, 0, 1920, 1080), new(b, 1000, 0, 1920, 1080)]));
        Assert.IsFalse(DisplayLayoutGeometry.IsContiguous([
            new(a, 0, 0, 1920, 1080), new(b, 2500, 0, 1920, 1080)]));
    }

    [TestMethod]
    public void Geometry_snaps_edges_and_alignments_within_threshold()
    {
        var a = Id(); var b = Id();
        var snapped = DisplayLayoutGeometry.Snap(new(b, 1914, 7, 1920, 1080),
            [new(a, 0, 0, 1920, 1080)], 10);
        Assert.AreEqual(new DesktopPosition(1920, 0), snapped);
    }

    [TestMethod]
    public void Geometry_snaps_near_edges_to_exact_native_contiguity_and_preserves_parallel_offset()
    {
        var moving = Id(); var primary = Id();
        var snapped = DisplayLayoutGeometry.SnapAdjacentEdge(
            new(moving, -1954, -39, 1920, 1080),
            [new(primary, 0, 0, 1920, 1080)], 64);

        Assert.AreEqual(new DesktopPosition(-1920, -39), snapped);
    }

    [TestMethod]
    public void Geometry_snaps_top_bottom_portrait_and_negative_edges_but_not_when_dragged_away()
    {
        var moving = Id(); var other = Id();
        Assert.AreEqual(new DesktopPosition(-200, -1920), DisplayLayoutGeometry.SnapAdjacentEdge(
            new(moving, -200, -1950, 1080, 1920), [new(other, 0, 0, 1920, 1080)], 40));
        Assert.AreEqual(new DesktopPosition(1920, 240), DisplayLayoutGeometry.SnapAdjacentEdge(
            new(moving, 1950, 240, 1080, 1920), [new(other, 0, 0, 1920, 1080)], 40));
        Assert.AreEqual(new DesktopPosition(2100, 240), DisplayLayoutGeometry.SnapAdjacentEdge(
            new(moving, 2100, 240, 1080, 1920), [new(other, 0, 0, 1920, 1080)], 40));
    }

    [TestMethod]
    public void Pending_layout_requires_identity_and_semantic_change()
    {
        var id = Id();
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Entry(id, 0, 0, primary: true)));
        Assert.IsFalse(model.CanApplyPendingLayout);
        model.MovePending(id, new(10, -10));
        Assert.IsTrue(model.CanApplyPendingLayout);

        var unresolved = new DisplayTopologyViewModel();
        unresolved.Update(new(DateTimeOffset.UtcNow,
            [Entry(id, 0, 0, primary: true) with
            { Identity = new(null, IdentityResult.Unavailable, IdentityConfidence.Insufficient, "fixture", []) }], []));
        Assert.IsFalse(unresolved.CanApplyPendingLayout);
    }

    [TestMethod]
    public void Primary_candidate_is_ephemeral_no_op_for_current_primary_and_resettable()
    {
        var primary = Id(); var other = Id();
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Entry(primary, 0, 0, primary: true), Entry(other, 1920, 0)));

        Assert.IsFalse(model.SetPendingPrimary(primary));
        Assert.IsFalse(model.HasPendingChanges);
        Assert.IsTrue(model.SetPendingPrimary(other));
        Assert.AreEqual(other, model.PendingPrimaryIdentity);
        Assert.IsTrue(model.CanApplyPendingLayout);
        Assert.IsTrue(model.CreateLayoutRequest().Displays.Single(target => target.DisplayId == other).Primary);
        Assert.IsFalse(model.CreateLayoutRequest().Displays.Single(target => target.DisplayId == primary).Primary);

        Assert.IsTrue(model.CancelPending());
        Assert.IsNull(model.PendingPrimaryIdentity);
        Assert.IsFalse(model.HasPendingChanges);
    }

    [TestMethod]
    public void Material_topology_change_invalidates_pending_primary_candidate()
    {
        var primary = Id(); var other = Id();
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Entry(primary, 0, 0, primary: true), Entry(other, 1920, 0)));
        model.SetPendingPrimary(other);

        model.Update(Snapshot(Entry(primary, 0, 0, primary: true), Entry(other, 1920, 200)));

        Assert.IsNull(model.PendingPrimaryIdentity);
        Assert.IsFalse(model.HasPendingChanges);
    }

    [TestMethod]
    public async Task Layout_service_changes_primary_and_preserves_the_rest_of_topology()
    {
        var first = Id(); var second = Id();
        var snapshot = Snapshot(Entry(first, 0, 0, primary: true), Entry(second, 1920, 120));
        var applier = new Applier();
        var service = new DisplayLayoutService(new Provider(snapshot), applier, new Transitions());
        var request = new DisplayLayoutRequest(snapshot.Displays.Select(entry =>
        {
            var id = entry.Identity!.Id!.Value;
            return new DisplayLayoutTarget(id, entry.Display.IsPrimary, id == second,
                entry.Display.Position, entry.Display.Position,
                entry.Display.Resolution, entry.Display.RefreshRate, entry.Display.Orientation);
        }).ToArray());

        var result = await service.ApplyAsync(request);

        Assert.IsTrue(result.Succeeded);
        var targets = applier.Profile!.Displays;
        Assert.IsTrue(targets.Single(target => target.DisplayId == second).Primary);
        Assert.AreEqual(new DesktopPosition(0, 0), targets.Single(target => target.DisplayId == second).Position);
        Assert.AreEqual(new DesktopPosition(-1920, -120), targets.Single(target => target.DisplayId == first).Position);
        Assert.AreEqual(snapshot.Displays[0].Display.Resolution,
            targets.Single(target => target.DisplayId == first).Resolution);
        Assert.AreEqual(snapshot.Displays[1].Display.RefreshRate,
            targets.Single(target => target.DisplayId == second).RefreshRate);
    }

    [TestMethod]
    public async Task Layout_service_rejects_stale_primary_state_before_native_apply()
    {
        var first = Id(); var second = Id();
        var baseline = Snapshot(Entry(first, 0, 0, primary: true), Entry(second, 1920, 0));
        var changed = Snapshot(Entry(first, 0, 0), Entry(second, 1920, 0, primary: true));
        var applier = new Applier();
        var service = new DisplayLayoutService(new Provider(changed), applier, new Transitions());
        var request = new DisplayLayoutRequest(baseline.Displays.Select(entry =>
        {
            var id = entry.Identity!.Id!.Value;
            return new DisplayLayoutTarget(id, entry.Display.IsPrimary, id == second,
                entry.Display.Position, entry.Display.Position,
                entry.Display.Resolution, entry.Display.RefreshRate, entry.Display.Orientation);
        }).ToArray());

        var result = await service.ApplyAsync(request);

        Assert.AreEqual(ProfileApplyStatus.FailedBeforeMutation, result.ApplyResult.Status);
        Assert.IsFalse(result.ApplyResult.NativeMutationAttempted);
        Assert.IsNull(applier.Profile);
    }

    [TestMethod]
    public async Task Layout_service_builds_ephemeral_profile_preserving_mode_and_primary()
    {
        var first = Id(); var second = Id();
        var snapshot = Snapshot(Entry(first, 0, 0, primary: true), Entry(second, 1920, 0));
        var applier = new Applier();
        var transitions = new Transitions();
        var service = new DisplayLayoutService(new Provider(snapshot), applier, transitions);
        var request = Request(snapshot, (second, new DesktopPosition(1920, 100)));

        var result = await service.ApplyAsync(request);

        Assert.IsTrue(result.Succeeded);
        Assert.IsNotNull(applier.Profile);
        Assert.AreEqual(1, applier.Profile.Displays.Count(target => target.Primary));
        Assert.AreEqual(new DesktopPosition(0, 0), applier.Profile.Displays.Single(target => target.Primary).Position);
        Assert.AreEqual(new DesktopPosition(1920, 100),
            applier.Profile.Displays.Single(target => target.DisplayId == second).Position);
        Assert.AreEqual(new DisplayResolution(1920, 1080),
            applier.Profile.Displays.Single(target => target.DisplayId == second).Resolution);
        Assert.AreEqual(1, transitions.Started);
        Assert.AreEqual(1, transitions.Finished);
    }

    [TestMethod]
    public async Task Layout_service_applies_requested_mode_while_validating_original_mode()
    {
        var id = Id();
        var snapshot = Snapshot(Entry(id, 0, 0, primary: true));
        var applier = new Applier();
        var service = new DisplayLayoutService(new Provider(snapshot), applier, new Transitions());
        var display = snapshot.Displays[0].Display;
        var target = new DisplayLayoutTarget(id, true, true, display.Position, display.Position,
            display.Resolution, display.RefreshRate, display.Orientation)
        {
            RequestedResolution = new(1280, 720),
            RequestedRefreshRate = new(60000, 1001),
            RequestedOrientation = DisplayOrientation.Portrait
        };

        var result = await service.ApplyAsync(new([target]));

        Assert.IsTrue(result.Succeeded);
        var applied = applier.Profile!.Displays.Single();
        Assert.AreEqual(new DisplayResolution(1280, 720), applied.Resolution);
        Assert.AreEqual(new RefreshRate(60000, 1001), applied.RefreshRate);
        Assert.AreEqual(DisplayOrientation.Portrait, applied.Orientation);
    }

    [TestMethod]
    public async Task Layout_service_rejects_stale_mode_before_requested_mode_mutation()
    {
        var id = Id();
        var baseline = Snapshot(Entry(id, 0, 0, primary: true));
        var changedEntry = Entry(id, 0, 0, primary: true);
        changedEntry = changedEntry with
        {
            Display = changedEntry.Display with { RefreshRate = new(120, 1) }
        };
        var applier = new Applier();
        var service = new DisplayLayoutService(new Provider(Snapshot(changedEntry)), applier,
            new Transitions());
        var display = baseline.Displays[0].Display;
        var target = new DisplayLayoutTarget(id, true, true, display.Position, display.Position,
            display.Resolution, display.RefreshRate, display.Orientation)
        {
            RequestedResolution = new(1280, 720), RequestedRefreshRate = new(60, 1)
        };

        var result = await service.ApplyAsync(new([target]));

        Assert.AreEqual(ProfileApplyStatus.FailedBeforeMutation, result.ApplyResult.Status);
        Assert.IsNull(applier.Profile);
    }

    [TestMethod]
    public async Task Layout_service_rejects_stale_route_fingerprint_before_native_apply()
    {
        var id = Id();
        var entry = Entry(id, 0, 0, primary: true) with
        {
            ConnectionEvidence = new(DisplayConnection.DisplayPort, "monitor", "adapter",
                "target-adapter", @"\\.\DISPLAY1", 0, 1, 0) { SourceAdapterId = "source-adapter" }
        };
        var snapshot = Snapshot(entry);
        var applier = new Applier();
        var service = new DisplayLayoutService(new Provider(snapshot), applier, new Transitions());
        var display = entry.Display;
        var target = new DisplayLayoutTarget(id, true, true, display.Position, display.Position,
            display.Resolution, display.RefreshRate, display.Orientation)
        {
            RouteFingerprint = "stale-route"
        };

        var result = await service.ApplyAsync(new([target]));

        Assert.AreEqual(ProfileApplyStatus.FailedBeforeMutation, result.ApplyResult.Status);
        Assert.IsNull(applier.Profile);
    }

    [TestMethod]
    public async Task Layout_service_canonicalizes_small_native_gap_before_apply_without_weakening_verification()
    {
        var primary = Id(); var secondary = Id();
        var snapshot = Snapshot(Entry(primary, 0, 0, primary: true), Entry(secondary, -1920, -39));
        var applier = new Applier();
        var service = new DisplayLayoutService(new Provider(snapshot), applier, new Transitions());
        var request = Request(snapshot, (secondary, new DesktopPosition(-1954, -39)));

        var result = await service.ApplyAsync(request);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(new DesktopPosition(-1920, -39),
            applier.Profile!.Displays.Single(target => target.DisplayId == secondary).Position);
    }

    [TestMethod]
    public async Task Moving_primary_is_canonicalized_without_changing_relative_geometry()
    {
        var primary = Id(); var other = Id();
        var snapshot = Snapshot(Entry(primary, 0, 0, primary: true), Entry(other, 1920, 0));
        var applier = new Applier();
        var service = new DisplayLayoutService(new Provider(snapshot), applier, new Transitions());
        var request = Request(snapshot, (primary, new DesktopPosition(1920, 0)),
            (other, new DesktopPosition(0, 0)));

        await service.ApplyAsync(request);

        Assert.AreEqual(new DesktopPosition(0, 0),
            applier.Profile!.Displays.Single(target => target.Primary).Position);
        Assert.AreEqual(new DesktopPosition(-1920, 0),
            applier.Profile.Displays.Single(target => target.DisplayId == other).Position);
    }

    [TestMethod]
    public async Task Layout_service_rejects_stale_topology_before_native_apply()
    {
        var first = Id(); var second = Id();
        var baseline = Snapshot(Entry(first, 0, 0, primary: true), Entry(second, 1920, 0));
        var changed = Snapshot(Entry(first, 0, 0, primary: true), Entry(second, 1920, 200));
        var applier = new Applier();
        var service = new DisplayLayoutService(new Provider(changed), applier, new Transitions());

        var result = await service.ApplyAsync(Request(baseline,
            (second, new DesktopPosition(1920, 100))));

        Assert.AreEqual(ProfileApplyStatus.FailedBeforeMutation, result.ApplyResult.Status);
        Assert.IsFalse(result.ApplyResult.NativeMutationAttempted);
        Assert.IsNull(applier.Profile);
        StringAssert.Contains(string.Join(" ", result.ApplyResult.Diagnostics), "changed");
    }

    [TestMethod]
    public async Task Layout_service_blocks_untrusted_identity_and_propagates_cancellation()
    {
        var id = Id();
        var entry = Entry(id, 0, 0, primary: true) with
        { Identity = new(null, IdentityResult.Ambiguous, IdentityConfidence.Ambiguous, "fixture", [id]) };
        var snapshot = new DisplaySnapshot(DateTimeOffset.UtcNow, [entry], []);
        var applier = new Applier();
        var service = new DisplayLayoutService(new Provider(snapshot), applier, new Transitions());
        var request = new DisplayLayoutRequest([new(id, true, true, new(0, 0), new(10, 0),
            new(1920, 1080), new(60, 1), DisplayOrientation.Landscape)]);

        var blocked = await service.ApplyAsync(request);
        Assert.AreEqual(ProfileApplyStatus.Ambiguous, blocked.ApplyResult.Status);
        Assert.IsNull(applier.Profile);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(async () =>
            await service.ApplyAsync(request, cancellation.Token));
    }

    [TestMethod]
    public async Task Layout_service_surfaces_transactional_rollback_outcome()
    {
        var id = Id();
        var snapshot = Snapshot(Entry(id, 0, 0, primary: true));
        var applier = new Applier
        {
            Result = new(ProfileApplyStatus.RolledBack, ["Previous topology restored and verified."],
                NativeMutationAttempted: true, RollbackAttempted: true, RollbackSucceeded: true,
                FinalTopologyVerified: true)
        };
        var service = new DisplayLayoutService(new Provider(snapshot), applier, new Transitions());

        var result = await service.ApplyAsync(Request(snapshot, (id, new DesktopPosition(10, 0))));

        Assert.AreEqual(ProfileApplyStatus.RolledBack, result.ApplyResult.Status);
        Assert.IsTrue(result.ApplyResult.RollbackSucceeded);
        Assert.IsFalse(result.Succeeded);
    }

    private static DisplayLayoutRequest Request(DisplaySnapshot snapshot,
        params (DisplayIdentity Id, DesktopPosition Position)[] changes) => new(snapshot.Displays.Select(entry =>
    {
        var id = entry.Identity!.Id!.Value;
        var requested = changes.FirstOrDefault(change => change.Id == id);
        return new DisplayLayoutTarget(id, entry.Display.IsPrimary, entry.Display.IsPrimary, entry.Display.Position,
            requested.Id == id ? requested.Position : entry.Display.Position, entry.Display.Resolution,
            entry.Display.RefreshRate, entry.Display.Orientation);
    }).ToArray());

    private static DisplaySnapshot Snapshot(params DisplayEntry[] entries)
    {
        var now = DateTimeOffset.UtcNow;
        return new(now, entries, [])
        {
            KnownDisplays = entries.Select(entry => new KnownDisplayState(new(
                entry.Identity!.Id!.Value, entry.Display.Name, new(), IdentityConfidence.Exact,
                now, now, null), true)).ToArray()
        };
    }

    private static DisplayEntry Entry(DisplayIdentity id, int x, int y, bool primary = false) => new(
        new DetectedDisplay(id.Value.GetHashCode(), "Display", "transient", true, primary,
            new(1920, 1080), new(60, 1), new(x, y), DisplayOrientation.Landscape,
            DisplayConnection.DisplayPort, null, null), [])
    { Identity = new(id, IdentityResult.Matched, IdentityConfidence.Exact, "fixture", []) };

    private static DisplayIdentity Id() => DisplayIdentity.Create();

    private sealed class Provider(DisplaySnapshot snapshot) : IDisplayProvider
    {
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(snapshot);
        }
    }

    private sealed class Applier : IDisplayProfileApplier
    {
        public DisplayProfile? Profile { get; private set; }
        public ProfileApplyResult Result { get; init; } = new(ProfileApplyStatus.Applied, ["verified"],
            NativeMutationAttempted: true, FinalTopologyVerified: true);
        public Task<ProfileApplyResult> ApplyAsync(DisplayProfile profile,
            IReadOnlyList<KnownDisplay> knownDisplays, DisplayProfileApplyContext context,
            CancellationToken cancellationToken = default)
        {
            Profile = profile;
            return Task.FromResult(Result);
        }
    }

    private sealed class Transitions : IProfileTransitionCoordinator
    {
        public int Started { get; private set; }
        public int Finished { get; private set; }
        public void BeginProfileTransition() => Started++;
        public void BeginPostApplyConvergence() => Finished++;
    }
}
