using DisplayCore.Application.Displays;
using DisplayCore.Application.Presentation;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;
using DisplayCore.Platform.Windows.Persistence;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class InterfaceWorkflowTests
{
    [TestMethod]
    public void Hotkey_capture_uses_distinct_shared_theme_styles_for_idle_and_recording_states()
    {
        Assert.AreEqual("DisplayCoreHotkeyCaptureButtonStyle", HotkeyCapturePresentation.Style(false));
        Assert.AreEqual("DisplayCoreHotkeyCaptureArmedButtonStyle", HotkeyCapturePresentation.Style(true));
        Assert.AreNotEqual(HotkeyCapturePresentation.Style(false), HotkeyCapturePresentation.Style(true));
    }

    private static DisplayEntry Entry(DisplayIdentity id, int number, bool primary = false) => new(new(number,
        "Detected monitor", "route", true, primary, new(1920, 1080), new(60, 1), new(number * 1920, 0),
        DisplayOrientation.Landscape, DisplayConnection.DisplayPort, null, null), [])
        { Identity = new(id, IdentityResult.Matched, IdentityConfidence.Exact, "Fixture", []) };

    [TestMethod]
    public void Dashboard_profiles_put_current_first_then_use_name_order()
    {
        var now = DateTimeOffset.UtcNow;
        ProfileListPresentation Item(string name, bool current) => new(ProfilePresentation.CreatePreview(
            new(Guid.NewGuid(), name, [], now, now), []), current, false);
        CollectionAssert.AreEqual(new[] { "Zulu", "Alpha", "Beta" }, DashboardPresentation.OrderedProfiles(
            [Item("Beta", false), Item("Zulu", true), Item("Alpha", false)]).Select(p => p.Preview.Profile.Name).ToArray());
    }

    [TestMethod]
    public async Task Alias_roundtrip_retains_identity_detected_name_and_survives_route_changes()
    {
        var path = Path.Combine(Path.GetTempPath(), "DisplayCore-alias-" + Guid.NewGuid(), "aliases.json");
        try
        {
            var id = DisplayIdentity.Create();
            var aliases = new DisplayAliases(new JsonDisplayAliasStore(path));
            await aliases.SetAsync(id, "  Work  ");
            var reloaded = new DisplayAliases(new JsonDisplayAliasStore(path));
            await reloaded.LoadAsync();
            var vm = new DisplayTopologyViewModel();
            vm.Update(new(DateTimeOffset.UtcNow, [Entry(id, 29)], []), reloaded);
            Assert.AreEqual("Work", vm.Displays.Single().Name);
            Assert.AreEqual("Detected monitor", vm.Displays.Single().DetectedName);
            Assert.AreEqual(id, vm.SelectedIdentity);
            await reloaded.SetAsync(id, null);
            Assert.AreEqual("Detected monitor", reloaded.Resolve(id, "Detected monitor"));
            await aliases.LoadAsync();
            Assert.AreEqual("Detected monitor", aliases.Resolve(id, "Detected monitor"));
        }
        finally { if (Directory.Exists(Path.GetDirectoryName(path))) Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }

    [TestMethod]
    public async Task Display_badge_number_is_persistent_and_independent_of_the_windows_number()
    {
        var path = Path.Combine(Path.GetTempPath(), "DisplayCore-number-alias-" + Guid.NewGuid(), "aliases.json");
        try
        {
            var id = DisplayIdentity.Create();
            var aliases = new DisplayAliases(new JsonDisplayAliasStore(path));
            Assert.AreEqual(29, aliases.ResolveNumber(id, 29));

            await aliases.SetNumberAsync(id, 3);
            var reloaded = new DisplayAliases(new JsonDisplayAliasStore(path));
            await reloaded.LoadAsync();
            var vm = new DisplayTopologyViewModel();
            vm.Update(new(DateTimeOffset.UtcNow, [Entry(id, 29)], []), reloaded);

            Assert.AreEqual(3, vm.Displays.Single().DisplayNumber);
            Assert.AreEqual("Detected monitor", vm.Displays.Single().Name);
            await reloaded.SetAsync(id, "Laptop");
            Assert.AreEqual(3, reloaded.ResolveNumber(id, 29));
            await reloaded.SetNumberAsync(id, null);
            Assert.AreEqual(29, reloaded.ResolveNumber(id, 29));
            Assert.AreEqual("Laptop", reloaded.Resolve(id, "Detected monitor"));
        }
        finally { if (Directory.Exists(Path.GetDirectoryName(path))) Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }

    [TestMethod]
    public async Task Legacy_display_name_schema_remains_readable()
    {
        var directory = Path.Combine(Path.GetTempPath(), "DisplayCore-legacy-alias-" + Guid.NewGuid());
        var path = Path.Combine(directory, "aliases.json");
        try
        {
            Directory.CreateDirectory(directory);
            var id = DisplayIdentity.Create();
            await File.WriteAllTextAsync(path,
                $$"""{"SchemaVersion":1,"Aliases":[{"DisplayId":{"Value":"{{id.Value}}"},"Name":"Legacy"}]}""");
            var aliases = new DisplayAliases(new JsonDisplayAliasStore(path));

            await aliases.LoadAsync();

            Assert.AreEqual("Legacy", aliases.Resolve(id, "Detected monitor"));
            Assert.AreEqual(7, aliases.ResolveNumber(id, 7));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [DataTestMethod]
    [DataRow(0)][DataRow(-1)][DataRow(100)]
    public void Invalid_display_badge_number_is_rejected(int number) =>
        Assert.ThrowsException<DisplayAliasException>(() => DisplayAliases.ValidateNumber(number));
    [DataTestMethod]
    [DataRow("")][DataRow("   ")][DataRow("Name\n")][DataRow("Bad\tname")]
    public void Invalid_alias_is_rejected(string name) =>
        Assert.ThrowsException<DisplayAliasException>(() => DisplayAliases.Validate(name));

    [TestMethod]
    public void Dashboard_count_and_presentation_relative_time_are_session_scoped()
    {
        var clock = new Clock();
        var state = new DashboardRecencyPresentation(clock);
        Assert.AreEqual("", state.Text);
        Assert.AreEqual("1 Active Display", DashboardPresentation.ActiveCount(1));
        Assert.AreEqual("3 Active Displays", DashboardPresentation.ActiveCount(3));
        state.PresentationUpdated(); Assert.AreEqual("Updated just now", state.Text);
        clock.Seconds = 10; Assert.AreEqual("Updated 10s ago", state.Text);
        clock.Seconds = 59; Assert.AreEqual("Updated 50s ago", state.Text);
        clock.Seconds = 60; Assert.AreEqual("Updated 1 min ago", state.Text);
        clock.Seconds = 120; Assert.AreEqual("Updated 2 mins ago", state.Text);
        clock.Seconds = 59 * 60; Assert.AreEqual("Updated 59 mins ago", state.Text);
        clock.Seconds = 60 * 60; Assert.AreEqual("Updated 1 hour ago", state.Text);
        clock.Seconds = 119 * 60; Assert.AreEqual("Updated 1 hour ago", state.Text);
        clock.Seconds = 120 * 60; Assert.AreEqual("Updated 2 hours ago", state.Text);
    }

    [DataTestMethod]
    [DataRow(0, "Check the monitor's power, cable, and input, then open Windows Display Settings.")]
    [DataRow(1, "1 display found")]
    [DataRow(3, "3 displays found")]
    public void Display_troubleshooting_refresh_result_is_clear_for_every_outcome(
        int displayCount, string expected) =>
        Assert.AreEqual(expected, DisplayTroubleshootingPresentation.RefreshResult(displayCount));

    [TestMethod]
    public void Automatic_presentation_update_resets_visible_recency_without_changing_manual_timestamp()
    {
        var clock = new Clock();
        var state = new DashboardRecencyPresentation(clock);
        state.ManualRefreshCompleted();
        var manual = state.LastManualRefreshAt;
        clock.Seconds = 240;

        state.PresentationUpdated();

        Assert.AreEqual(manual, state.LastManualRefreshAt);
        Assert.AreEqual(DateTimeOffset.UnixEpoch.AddSeconds(240), state.LastPresentationUpdateAt);
        Assert.AreEqual("Updated just now", state.Text);
    }

    [TestMethod]
    public void Successful_manual_refresh_updates_both_recency_timestamps()
    {
        var clock = new Clock { Seconds = 35 };
        var state = new DashboardRecencyPresentation(clock);

        state.ManualRefreshCompleted();

        Assert.AreEqual(DateTimeOffset.UnixEpoch.AddSeconds(35), state.LastManualRefreshAt);
        Assert.AreEqual(state.LastManualRefreshAt, state.LastPresentationUpdateAt);
        Assert.AreEqual("Updated just now", state.Text);
    }

    [TestMethod]
    public void Refresh_state_ignores_duplicates_and_returns_to_idle_after_completion_or_failure()
    {
        var state = new RefreshInteractionState();
        Assert.IsTrue(state.TryBegin());
        Assert.IsTrue(state.IsRefreshing);
        Assert.IsFalse(state.TryBegin());
        state.End();
        Assert.IsFalse(state.IsRefreshing);
        Assert.IsTrue(state.TryBegin());
        state.End();
        Assert.IsFalse(state.IsRefreshing);
    }

    [TestMethod]
    public void Refresh_motion_respects_system_animation_preference()
    {
        Assert.IsTrue(RefreshPresentation.UsesRotation(animationsEnabled: true));
        Assert.IsFalse(RefreshPresentation.UsesRotation(animationsEnabled: false));
        Assert.IsTrue(RefreshPresentation.RotationDuration < TimeSpan.FromSeconds(1));
    }

    [DataTestMethod]
    [DataRow(0, 760)]
    [DataRow(100, 660)]
    [DataRow(759, 1)]
    [DataRow(760, 0)]
    [DataRow(800, 720)]
    [DataRow(1520, 0)]
    public void Refresh_finishes_at_the_next_complete_rotation_boundary(
        int elapsedMilliseconds,
        int expectedRemainingMilliseconds)
    {
        Assert.AreEqual(
            TimeSpan.FromMilliseconds(expectedRemainingMilliseconds),
            RefreshPresentation.RemainingToRotationBoundary(
                TimeSpan.FromMilliseconds(elapsedMilliseconds)));
    }

    [TestMethod]
    public void Transient_confirmation_is_concise_and_has_a_four_second_lifecycle()
    {
        Assert.AreEqual("Profile applied: All 3",
            TransientToastPresentation.Message("Profile applied: All 3", null));
        Assert.AreEqual("Wallpaper applied — Display 2",
            TransientToastPresentation.Message("Wallpaper applied", "Display 2"));
        Assert.AreEqual(TimeSpan.FromSeconds(4), TransientToastPresentation.TotalDuration);
    }

    [TestMethod]
    public void Transient_warning_banner_remains_readable_then_fades_by_ten_seconds()
    {
        Assert.AreEqual(TimeSpan.FromSeconds(9), TransientBannerPresentation.FullyVisibleDuration);
        Assert.AreEqual(TimeSpan.FromSeconds(1), TransientBannerPresentation.FadeOutDuration);
        Assert.AreEqual(TimeSpan.FromSeconds(10), TransientBannerPresentation.TotalDuration);
        Assert.AreEqual(
            TransientBannerPresentation.Signature("Profile unavailable", "Display missing", 2),
            TransientBannerPresentation.Signature("Profile unavailable", "Display missing", 2));
        Assert.AreNotEqual(
            TransientBannerPresentation.Signature("Profile unavailable", "Display missing", 2),
            TransientBannerPresentation.Signature("Profile unavailable", "Another display", 2));
    }

    [TestMethod]
    public void Shared_motion_policy_is_restrained_and_monotonic()
    {
        Assert.AreEqual(TimeSpan.FromMilliseconds(260), MotionPresentation.EnterDuration);
        Assert.AreEqual(TimeSpan.FromMilliseconds(220), MotionPresentation.ExitDuration);
        Assert.AreEqual(TimeSpan.FromMilliseconds(220), MotionPresentation.PageDuration);
        Assert.AreEqual(TimeSpan.FromMilliseconds(180), MotionPresentation.StateDuration);
        Assert.AreEqual(TimeSpan.FromMilliseconds(200), MotionPresentation.ThemeDuration);
        Assert.AreEqual(6, MotionPresentation.PageOffset);
        Assert.AreEqual(0, MotionPresentation.EaseOut(0), .001);
        Assert.AreEqual(1, MotionPresentation.EaseOut(1), .001);
        Assert.IsTrue(MotionPresentation.EaseOut(.5) > .5);
        Assert.AreEqual(0, MotionPresentation.EaseInOut(0), .001);
        Assert.AreEqual(1, MotionPresentation.EaseInOut(1), .001);
    }

    [TestMethod]
    public void Profile_apply_feedback_uses_known_missing_display_names_without_diagnostics()
    {
        var one = ProfileCommandFeedbackPresentation.Create("All 3", ProfileApplyStatus.Unavailable,
            ["Odyssey"]);
        Assert.AreEqual("Can't apply “All 3”", one!.Title);
        Assert.AreEqual("Odyssey isn't connected right now.", one.Message);

        var two = ProfileCommandFeedbackPresentation.Create("All 3", ProfileApplyStatus.Unavailable,
            ["Odyssey", "Vertical"]);
        Assert.AreEqual("2 displays in this profile aren't connected.", two!.Message);

        var unresolved = ProfileCommandFeedbackPresentation.Create("All 3", ProfileApplyStatus.Ambiguous,
            ["Odyssey"]);
        Assert.AreEqual("One of the displays in this profile isn't connected.", unresolved!.Message);
    }
    [DataTestMethod]
    [DataRow(0d, 180d)]
    [DataRow(300d, 148d)]
    [DataRow(350d, 168d)]
    [DataRow(500d, 180d)]
    public void Dashboard_profile_preview_width_is_readable_and_bounded(double available, double expected) =>
        Assert.AreEqual(expected, ProfilePreviewPresentation.DashboardWidth(available), .001);

    [DataTestMethod]
    [DataRow(0d, 270d)]
    [DataRow(500d, 190d)]
    [DataRow(700d, 190d)]
    [DataRow(875d, 236.25d)]
    [DataRow(1200d, 270d)]
    public void Profiles_page_preview_width_scales_proportionally_within_bounds(double available, double expected) =>
        Assert.AreEqual(expected, ProfilePreviewPresentation.ProfilesWidth(available), .001);

    [DataTestMethod]
    [DataRow(0d, 1160d)]
    [DataRow(800d, 788d)]
    [DataRow(1100d, 1088d)]
    [DataRow(1172d, 1160d)]
    [DataRow(1600d, 1588d)]
    [DataRow(2560d, 2548d)]
    public void Profile_rows_follow_the_available_viewport_width(
        double available, double expected) =>
        Assert.AreEqual(expected, ProfilePreviewPresentation.ProfilesRowWidth(available), .001);

    [DataTestMethod]
    [DataRow(180, 256)]
    [DataRow(256, 256)]
    [DataRow(320, 512)]
    [DataRow(480, 512)]
    [DataRow(800, 1024)]
    [DataRow(1200, 1200)]
    public void Wallpaper_preview_decode_sizes_share_bounded_cache_buckets(int requested, int expected) =>
        Assert.AreEqual(expected, ProfilePreviewPresentation.DecodePixelWidth(requested));

    [DataTestMethod]
    [DataRow(0d, 1d, .5d, 280d)]
    [DataRow(600d, 1d, .5d, 350d)]
    [DataRow(900d, 1d, .5d, 500d)]
    [DataRow(1400d, 1d, .5d, 520d)]
    [DataRow(900d, 1d, .2d, 280d)]
    public void Displays_topology_height_tracks_available_width_with_sensible_limits(
        double availableWidth,
        double topologyWidth,
        double topologyHeight,
        double expected)
    {
        Assert.AreEqual(expected,
            TopologyViewportPresentation.HeightForWidth(
                availableWidth, topologyWidth, topologyHeight), .001);
    }

    [TestMethod]
    public void Consumed_wheel_delta_is_preserved_when_profile_list_can_scroll()
    {
        Assert.IsTrue(ScrollRouting.TryGetTargetOffset(100, 500, -17, out var down));
        Assert.AreEqual(117, down);
        Assert.IsTrue(ScrollRouting.TryGetTargetOffset(100, 500, 23, out var up));
        Assert.AreEqual(77, up);
    }

    [TestMethod]
    public void Wheel_is_released_for_chaining_at_profile_list_boundaries()
    {
        Assert.IsFalse(ScrollRouting.TryGetTargetOffset(0, 500, 120, out var top));
        Assert.AreEqual(0, top);
        Assert.IsFalse(ScrollRouting.TryGetTargetOffset(500, 500, -120, out var bottom));
        Assert.AreEqual(500, bottom);
    }

    [TestMethod]
    public void Routed_wheel_fallback_is_suppressed_after_native_scroll_moves_the_host()
    {
        Assert.IsFalse(ScrollRouting.TryGetFallbackTarget(100, 124, 500, -120, out var target));
        Assert.AreEqual(124, target);
    }

    [TestMethod]
    public void Routed_wheel_fallback_preserves_accumulated_physical_wheel_delta()
    {
        Assert.IsTrue(ScrollRouting.TryGetFallbackTarget(100, 100, 500, -37, out var target));
        Assert.AreEqual(137, target);
    }

    [TestMethod]
    public void Wheel_resolver_selects_nearest_scrollable_visual_ancestor()
    {
        var outer = new ScrollNode("outer", null, true);
        var ignored = new ScrollNode("not-scrollable", outer, false);
        var inner = new ScrollNode("inner", ignored, true);
        var button = new ScrollNode("button", inner, false);

        var result = ScrollRouting.FindNearest(button, node => node.Parent, node => node.Scrollable);

        Assert.AreSame(inner, result);
    }

    [TestMethod]
    public void Wheel_resolver_ignores_non_scrollable_ancestor_and_finds_page_owner()
    {
        var page = new ScrollNode("page", null, true);
        var card = new ScrollNode("card", page, false);
        var text = new ScrollNode("details", card, false);

        Assert.AreSame(page, ScrollRouting.FindNearest(text, node => node.Parent, node => node.Scrollable));
    }

    [TestMethod]
    public void Wheel_resolver_finds_native_gallery_scroll_owner_before_outer_page()
    {
        var outer = new ScrollNode("outer", null, true);
        var gallery = new ScrollNode("grid-view-scroll-viewer", outer, true);
        var image = new ScrollNode("image", gallery, false);

        Assert.AreSame(gallery, ScrollRouting.FindNearest(image, node => node.Parent, node => node.Scrollable));
    }

    [TestMethod]
    public void Wheel_resolver_safely_ignores_disconnected_visual()
    {
        ScrollNode? disconnected = null;

        Assert.IsNull(ScrollRouting.FindNearest(disconnected, node => node.Parent, node => node.Scrollable));
    }

    private sealed record ScrollNode(string Name, ScrollNode? Parent, bool Scrollable);

    [DataTestMethod]
    [DataRow(899d, true)]
    [DataRow(900d, false)]
    public void Dashboard_profile_drawer_uses_overlay_only_when_main_content_would_be_constrained(
        double width, bool expected) =>
        Assert.AreEqual(expected, ContextPanelPresentation.DashboardUsesOverlay(width));

    [DataTestMethod]
    [DataRow(800d, 400d)]
    [DataRow(1000d, 400d)]
    [DataRow(1600d, 440d)]
    public void Dashboard_profile_drawer_width_is_proportional_and_bounded(double width, double expected) =>
        Assert.AreEqual(expected, ContextPanelPresentation.DashboardWidth(width), .001);

    [DataTestMethod]
    [DataRow(999d, true)]
    [DataRow(1000d, false)]
    public void Wallpaper_panel_uses_overlay_near_the_minimum_window(double width, bool expected) =>
        Assert.AreEqual(expected, ContextPanelPresentation.WallpaperUsesOverlay(width));

    [DataTestMethod]
    [DataRow(800d, 360d)]
    [DataRow(1200d, 408d)]
    [DataRow(1800d, 420d)]
    public void Wallpaper_panel_width_is_restrained_and_bounded(double width, double expected) =>
        Assert.AreEqual(expected, ContextPanelPresentation.WallpaperWidth(width), .001);

    [DataTestMethod]
    [DataRow(0d, 20d)]
    [DataRow(500d, 20d)]
    [DataRow(700d, 56d)]
    [DataRow(900d, 84d)]
    public void Context_panel_bottom_inset_preserves_space_without_crushing_short_windows(
        double height, double expected) =>
        Assert.AreEqual(expected, ContextPanelPresentation.BottomInset(height), .001);

    [DataTestMethod]
    [DataRow(700d, 3)]
    [DataRow(900d, 4)]
    [DataRow(1050d, 4)]
    [DataRow(1200d, 5)]
    [DataRow(1800d, 5)]
    public void Wallpaper_gallery_adapts_columns_from_available_width(double width, int expectedColumns)
    {
        var layout = WallpaperGalleryLayout.Measure(width);
        Assert.AreEqual(expectedColumns, layout.Columns);
        Assert.AreEqual((width - WallpaperGalleryLayout.ViewportAllowance) / expectedColumns,
            layout.ItemWidth, .001);
        Assert.IsTrue(layout.Columns * layout.ItemWidth <=
            width - WallpaperGalleryLayout.ViewportAllowance + .001);
    }

    [TestMethod]
    public void Wallpaper_gallery_reserves_room_for_scrollbar_and_item_gutters()
    {
        var layout = WallpaperGalleryLayout.Measure(700);

        var contentWidth = layout.Columns *
            (layout.ItemWidth - WallpaperGalleryLayout.ItemSpacing);
        var gutterWidth = layout.Columns * WallpaperGalleryLayout.ItemSpacing;

        Assert.AreEqual(3, layout.Columns);
        Assert.IsTrue(contentWidth + gutterWidth <=
            700 - WallpaperGalleryLayout.ViewportAllowance + .001);
    }

    [DataTestMethod]
    [DataRow(520d, 2)]
    [DataRow(700d, 3)]
    [DataRow(1050d, 4)]
    [DataRow(1800d, 5)]
    public void Wallpaper_gallery_cards_fill_their_responsive_slots(double width, int columns)
    {
        var layout = WallpaperGalleryLayout.Measure(width);
        var occupiedWidth = layout.Columns
            * (WallpaperGalleryLayout.CardWidth(layout.ItemWidth)
                + WallpaperGalleryLayout.ItemSpacing);

        Assert.AreEqual(columns, layout.Columns);
        Assert.AreEqual(width - WallpaperGalleryLayout.ViewportAllowance,
            occupiedWidth, .001);
        Assert.IsTrue(WallpaperGalleryLayout.PreviewHeight(layout.ItemWidth)
            >= WallpaperGalleryLayout.MinimumPreviewHeight);
        Assert.IsTrue(WallpaperGalleryLayout.PreviewHeight(layout.ItemWidth)
            <= WallpaperGalleryLayout.MaximumPreviewHeight);
        Assert.AreEqual(WallpaperGalleryLayout.CardHeight(layout.ItemWidth)
            + WallpaperGalleryLayout.ItemSpacing,
            WallpaperGalleryLayout.ItemHeight(layout.ItemWidth), .001);
    }
    [TestMethod]
    public void Wallpaper_removal_selector_is_a_compact_rounded_square()
    {
        Assert.AreEqual(18, WallpaperSelectionPresentation.SelectorSize);
        Assert.AreEqual(4.5, WallpaperSelectionPresentation.SelectorCornerRadius);
        Assert.AreEqual(9, WallpaperSelectionPresentation.SelectorInset);
    }
    [TestMethod]
    public void Current_wallpaper_uses_native_observation_not_saved_intent()
    {
        var entry = Entry(DisplayIdentity.Create(), 0) with
        {
            Wallpaper = new(@"C:\Fixtures\observed.jpg", null, "Fixture", true,
                Application.Wallpapers.WallpaperRestoreState.Current, null)
        };
        var vm = new DisplayTopologyViewModel(); vm.Update(new(DateTimeOffset.UtcNow, [entry], []));
        Assert.AreEqual(entry.Wallpaper.CurrentPath, vm.SelectedDisplay!.CurrentWallpaperPath);
    }
    [TestMethod]
    public void Profile_creation_cancel_discards_selection_and_name()
    {
        var a = DisplayIdentity.Create(); var b = DisplayIdentity.Create();
        var state = new ProfileCreationState(); state.Open([a, b]); state.Select(a, false); state.Name = "Work";
        Assert.IsTrue(state.Selected.SetEquals([b]));
        state.Close(); Assert.IsFalse(state.IsOpen); Assert.AreEqual(0, state.Selected.Count); Assert.AreEqual("", state.Name);
    }
    [TestMethod]
    public async Task Selected_subset_capture_uses_fresh_geometry_rebases_primary_and_does_not_apply()
    {
        var a = DisplayIdentity.Create(); var b = DisplayIdentity.Create();
        var store = new ProfileStore();
        var service = new DisplayProfileService(new Displays([Entry(a, 0, true), Entry(b, 1)]), store,
            new NoApply(), new NoTransition());
        var profile = await service.CaptureSelectedAsync(" Portrait ", new HashSet<DisplayIdentity> { b });
        Assert.AreEqual("Portrait", profile.Name);
        Assert.AreEqual(b, profile.Displays.Single(t => t.Enabled).DisplayId);
        Assert.IsTrue(profile.Displays.Single(t => t.Enabled).Primary);
        Assert.AreEqual(new DesktopPosition(0, 0), profile.Displays.Single(t => t.Enabled).Position);
        Assert.IsFalse(profile.Displays.Single(t => t.DisplayId == a).Enabled);
        Assert.AreEqual(0, DisplayProfileValidator.Validate(profile).Count);
        await Assert.ThrowsExceptionAsync<DuplicateDisplayProfileException>(() => service.CaptureSelectedAsync("Portrait", new HashSet<DisplayIdentity> { b }));
        await Assert.ThrowsExceptionAsync<DisplayProfileException>(() => service.CaptureSelectedAsync("Empty", new HashSet<DisplayIdentity>()));
        await Assert.ThrowsExceptionAsync<DisplayProfileException>(() => service.CaptureSelectedAsync(" ", new HashSet<DisplayIdentity> { b }));
    }

    [TestMethod]
    public async Task Non_contiguous_subset_capture_removes_the_excluded_middle_display_gap()
    {
        var a = DisplayIdentity.Create(); var b = DisplayIdentity.Create(); var c = DisplayIdentity.Create();
        var service = new DisplayProfileService(new Displays([
            Entry(a, 0, true), Entry(b, 1), Entry(c, 2)]), new ProfileStore(), new NoApply(), new NoTransition());

        var profile = await service.CaptureSelectedAsync("Laptop and vertical", new HashSet<DisplayIdentity> { a, c });

        Assert.AreEqual(new DesktopPosition(0, 0), profile.Displays.Single(target => target.DisplayId == a).Position);
        Assert.AreEqual(new DesktopPosition(1920, 0), profile.Displays.Single(target => target.DisplayId == c).Position);
        Assert.IsFalse(profile.Displays.Single(target => target.DisplayId == b).Enabled);
    }
    [TestMethod]
    public async Task Profile_rename_preserves_identity_and_topology_and_rejects_duplicate_name()
    {
        var id = DisplayIdentity.Create(); var other = DisplayIdentity.Create();
        var store = new ProfileStore();
        var service = new DisplayProfileService(new Displays([Entry(id, 0, true), Entry(other, 1)]), store,
            new NoApply(), new NoTransition());
        var main = await service.CaptureSelectedAsync("Main", new HashSet<DisplayIdentity> { id });
        await service.CaptureSelectedAsync("Portrait", new HashSet<DisplayIdentity> { other });

        var renamed = await service.RenameAsync(main.Id, "  Work  ");

        Assert.AreEqual(main.Id, renamed.Id);
        Assert.AreEqual("Work", renamed.Name);
        CollectionAssert.AreEqual(main.Displays.ToArray(), renamed.Displays.ToArray());
        await Assert.ThrowsExceptionAsync<DisplayProfileException>(() => service.RenameAsync(main.Id, "portrait"));
        await Assert.ThrowsExceptionAsync<DisplayProfileException>(() => service.RenameAsync(main.Id, " "));
    }
    private sealed class Clock : TimeProvider { public int Seconds; public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddSeconds(Seconds); }
    private sealed class Displays(DisplayEntry[] entries) : IDisplayProvider
    { public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default) => Task.FromResult(new DisplaySnapshot(DateTimeOffset.UtcNow, entries, [])); }
    private sealed class ProfileStore : IDisplayProfileStore, IDisplayProfileStoreSession
    {
        public IReadOnlyList<DisplayProfile> Profiles { get; private set; } = [];
        public Task<IDisplayProfileStoreSession> OpenAsync(CancellationToken cancellationToken = default) => Task.FromResult<IDisplayProfileStoreSession>(this);
        public Task SaveAsync(IReadOnlyList<DisplayProfile> profiles, CancellationToken cancellationToken = default) { Profiles = profiles; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class NoApply : IDisplayProfileApplier
    { public Task<ProfileApplyResult> ApplyAsync(DisplayProfile profile, IReadOnlyList<KnownDisplay> knownDisplays, DisplayProfileApplyContext context, CancellationToken cancellationToken = default) => throw new AssertFailedException("Capture must not apply."); }
    private sealed class NoTransition : IProfileTransitionCoordinator
    { public void BeginProfileTransition() => throw new AssertFailedException(); public void BeginPostApplyConvergence() => throw new AssertFailedException(); }
}
