using DisplayCore.Application.Displays;
using DisplayCore.Application.Presentation;
using DisplayCore.Application.Profiles;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class DisplayPresentationTests
{
    [TestMethod]
    public void Fresh_refresh_rate_updates_tile_and_selected_details_without_changing_selection()
    {
        var laptop = Id();
        var entry = Entry(laptop, "Laptop", 0, 0, 2560, 1600, primary: true);
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(entry));
        var revision = model.Revision;
        var changed = entry with { Display = entry.Display with { RefreshRate = new(240000, 1001) } };

        Assert.IsTrue(model.Update(Snapshot(changed)));
        Assert.AreEqual(revision + 1, model.Revision);
        Assert.AreEqual(laptop, model.SelectedIdentity);
        Assert.AreEqual(new RefreshRate(240000, 1001), model.Normalize().Single().Display.RefreshRate);
        Assert.AreEqual("239.76 Hz", model.SelectedDetails!.RefreshRate);
        Assert.IsFalse(model.Update(Snapshot(changed)));
        Assert.AreEqual(revision + 1, model.Revision);

        Assert.IsTrue(model.Update(Snapshot(entry))); // verified restoration
        Assert.AreEqual(new RefreshRate(60, 1), model.Displays.Single().RefreshRate);
        Assert.AreEqual("60 Hz", model.SelectedDetails!.RefreshRate);
    }

    [TestMethod]
    public void Product_version_prefers_semantic_informational_metadata_over_clr_version()
    {
        Assert.AreEqual("1.0.0-rc1.5.2",
            ProductVersionPresentation.Resolve("1.0.0-rc1.5.2", new Version(1, 0, 0, 0)));
    }

    [TestMethod]
    public void Product_version_fallback_does_not_require_informational_metadata()
    {
        Assert.AreEqual("1.0.0",
            ProductVersionPresentation.Resolve(null, new Version(1, 0, 0)));
    }

    [TestMethod]
    public void Topology_normalizes_positive_coordinates()
    {
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Entry(Id(), "Left", 100, 200, 1920, 1080),
            Entry(Id(), "Right", 2020, 200, 2560, 1440)));

        var layout = model.Normalize();

        Assert.AreEqual(0d, layout[0].X, 0.0001);
        Assert.AreEqual(0d, layout[0].Y, 0.0001);
        Assert.AreEqual(1d, layout[1].X + layout[1].Width, 0.0001);
    }

    [TestMethod]
    public void Topology_normalizes_negative_coordinates()
    {
        var left = Id();
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Entry(left, "Left", -1920, -300, 1920, 1080),
            Entry(Id(), "Primary", 0, 0, 2560, 1440, primary: true)));

        var layout = model.Normalize();

        Assert.AreEqual(0d, layout.Single(item => item.Display.Identity == left).X, 0.0001);
        Assert.IsTrue(layout.All(item => item.X is >= 0 and <= 1 && item.Y is >= 0 and <= 1));
    }

    [TestMethod]
    public void Portrait_display_is_visually_taller_than_wide()
    {
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Entry(Id(), "Portrait", 0, 0, 1920, 1080,
            orientation: DisplayOrientation.Portrait)));

        var tile = model.Normalize().Single();

        Assert.IsTrue(tile.Height > tile.Width);
    }

    [TestMethod]
    public void Topology_supports_arbitrary_monitor_counts()
    {
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Enumerable.Range(0, 7)
            .Select(index => Entry(Id(), $"Display {index}", index * 1280, 0, 1280, 720)).ToArray()));

        Assert.AreEqual(7, model.Normalize().Count);
    }

    [TestMethod]
    public void Primary_state_and_selection_use_persistent_identity()
    {
        var primary = Id();
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Entry(Id(), "Other", -1920, 0, 1920, 1080),
            Entry(primary, "Primary", 0, 0, 2560, 1440, primary: true)));

        Assert.AreEqual(primary, model.SelectedIdentity);
        Assert.IsTrue(model.SelectedDisplay!.IsPrimary);
    }

    [TestMethod]
    public void Selected_monitor_survives_equivalent_snapshot_refresh()
    {
        var first = Id();
        var second = Id();
        var model = new DisplayTopologyViewModel();
        var initial = Snapshot(Entry(first, "First", 0, 0, 1920, 1080, primary: true),
            Entry(second, "Second", 1920, 0, 1920, 1080));
        model.Update(initial);
        model.Select(second);
        var revision = model.Revision;

        var changed = model.Update(initial with { CapturedAt = initial.CapturedAt.AddSeconds(1) });

        Assert.IsFalse(changed);
        Assert.AreEqual(revision, model.Revision);
        Assert.AreEqual(second, model.SelectedIdentity);
    }

    [TestMethod]
    public void Identical_wallpaper_state_keeps_existing_presentation_instance()
    {
        var identity = Id();
        var entry = Entry(identity, "Display", 0, 0, 1920, 1080, primary: true) with
        {
            Wallpaper = new(null, null, "fixture", true, WallpaperRestoreState.NoImage, null)
        };
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(entry));
        var original = model.DiscoveredDisplays.Single();
        var revision = model.Revision;

        Assert.IsFalse(model.Update(Snapshot(entry)));
        Assert.AreSame(original, model.DiscoveredDisplays.Single());
        Assert.AreEqual(revision, model.Revision);
    }

    [TestMethod]
    public void Wallpaper_path_change_updates_presentation()
    {
        var identity = Id();
        var entry = Entry(identity, "Display", 0, 0, 1920, 1080, primary: true);
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(entry with
        {
            Wallpaper = new(@"C:\Fixtures\first.jpg", null, "fixture", true,
                WallpaperRestoreState.Current, null)
        }));

        Assert.IsTrue(model.Update(Snapshot(entry with
        {
            Wallpaper = new(@"C:\Fixtures\second.jpg", null, "fixture", true,
                WallpaperRestoreState.Current, null)
        })));
        Assert.AreEqual(@"C:\Fixtures\second.jpg", model.SelectedDisplay!.CurrentWallpaperPath);
    }

    [TestMethod]
    public void Wallpaper_convergence_state_only_update_does_not_rebuild_material_presentation()
    {
        var identity = Id();
        var entry = Entry(identity, "Display", 0, 0, 1920, 1080, primary: true);
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(entry with
        {
            Wallpaper = new(@"C:\Fixtures\stable.jpg", null, "fixture", true,
                WallpaperRestoreState.Settling, null)
        }));
        var revision = model.Revision;

        foreach (var state in new[]
        {
            WallpaperRestoreState.Pending,
            WallpaperRestoreState.Candidate,
            WallpaperRestoreState.Captured,
            WallpaperRestoreState.Current
        })
        {
            var changed = model.Update(Snapshot(entry with
            {
                Wallpaper = new(@"C:\Fixtures\stable.jpg", null, "fixture", true, state, null)
            }));

            Assert.IsFalse(changed,
                $"The {state} convergence transition must not rebuild all visible pages.");
            Assert.AreEqual(revision, model.Revision);
        }
        Assert.AreEqual(nameof(WallpaperRestoreState.Current), model.SelectedDisplay!.WallpaperState,
            "The latest observation must still be retained for later targeted presentation.");
    }

    [TestMethod]
    public void Wallpaper_file_availability_change_updates_presentation()
    {
        var directory = Path.Combine(Path.GetTempPath(), "DisplayCore-presentation-" + Guid.NewGuid());
        var path = Path.Combine(directory, "wallpaper.jpg");
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, "fixture");
        try
        {
            var identity = Id();
            var entry = Entry(identity, "Display", 0, 0, 1920, 1080, primary: true) with
            {
                Wallpaper = new(path, null, "fixture", true, WallpaperRestoreState.Current, null)
            };
            var model = new DisplayTopologyViewModel();
            Assert.IsTrue(model.Update(Snapshot(entry)));
            Assert.IsTrue(model.SelectedDisplay!.CurrentWallpaperAvailable);

            File.Delete(path);

            Assert.IsTrue(model.Update(Snapshot(entry)));
            Assert.IsFalse(model.SelectedDisplay!.CurrentWallpaperAvailable);
        }
        finally { Directory.Delete(directory, true); }
    }

    [TestMethod]
    public void Display_add_and_remove_each_advance_material_revision()
    {
        var first = Id();
        var second = Id();
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Entry(first, "First", 0, 0, 1920, 1080, primary: true)));
        var initial = model.Revision;

        Assert.IsTrue(model.Update(Snapshot(Entry(first, "First", 0, 0, 1920, 1080, primary: true),
            Entry(second, "Second", 1920, 0, 1920, 1080))));
        Assert.AreEqual(initial + 1, model.Revision);

        Assert.IsTrue(model.Update(Snapshot(Entry(first, "First", 0, 0, 1920, 1080, primary: true))));
        Assert.AreEqual(initial + 2, model.Revision);
    }

    [TestMethod]
    public void Transient_identity_gap_reuses_the_unique_topology_tile_without_assigning_identity()
    {
        var trusted = Presentation(Id(), 1920, 0, DisplayConnection.DisplayPort);
        var transient = Presentation(null, 1920, 0, DisplayConnection.DisplayPort);

        var index = DisplayVisualContinuity.FindReusableIndex([trusted], transient);

        Assert.AreEqual(0, index);
        Assert.IsNull(transient.Identity,
            "Visual continuity must not promote a transient endpoint to a trusted identity.");
    }

    [TestMethod]
    public void Transient_identity_gap_does_not_merge_ambiguous_overlapping_displays()
    {
        var transient = Presentation(null, 0, 0, DisplayConnection.DisplayPort);
        var candidates = new[]
        {
            Presentation(Id(), 0, 0, DisplayConnection.DisplayPort),
            Presentation(Id(), 0, 0, DisplayConnection.DisplayPort)
        };

        Assert.AreEqual(-1, DisplayVisualContinuity.FindReusableIndex(candidates, transient));
    }

    [TestMethod]
    public void Identical_external_models_in_distinct_positions_reuse_only_the_matching_tile()
    {
        var left = Presentation(Id(), -1920, 0, DisplayConnection.DisplayPort);
        var right = Presentation(Id(), 1920, 0, DisplayConnection.DisplayPort);
        var transientRight = Presentation(null, 1920, 0, DisplayConnection.DisplayPort);

        Assert.AreEqual(1, DisplayVisualContinuity.FindReusableIndex([left, right], transientRight));
    }

    [TestMethod]
    public void Complete_visual_plan_reserves_exact_identity_before_matching_anonymous_endpoint()
    {
        var firstId = Id();
        var secondId = Id();
        var existing = new[]
        {
            Presentation(firstId, 0, 0, DisplayConnection.DisplayPort),
            Presentation(secondId, 0, 0, DisplayConnection.DisplayPort)
        };
        var next = new[]
        {
            Presentation(null, 0, 0, DisplayConnection.DisplayPort),
            Presentation(secondId, 0, 0, DisplayConnection.DisplayPort)
        };

        var matches = DisplayVisualContinuity.MatchReusableIndices(existing, next);

        CollectionAssert.AreEqual(new[] { 0, 1 }, matches.ToArray());
        Assert.IsNull(next[0].Identity,
            "Reusing a visual must not assign trusted identity to an anonymous endpoint.");
    }

    [TestMethod]
    public void Single_transient_endpoint_retains_visual_when_windows_temporarily_changes_its_slot_metadata()
    {
        var existing = Presentation(Id(), 1920, 0, DisplayConnection.DisplayPort);
        var transient = Presentation(null, 0, 0, DisplayConnection.Unknown);

        var matches = DisplayVisualContinuity.MatchReusableIndices([existing], [transient]);

        CollectionAssert.AreEqual(new[] { 0 }, matches.ToArray());
    }

    [TestMethod]
    public void Complete_visual_plan_does_not_pair_ambiguous_anonymous_overlapping_endpoints()
    {
        var existing = new[]
        {
            Presentation(Id(), 0, 0, DisplayConnection.DisplayPort),
            Presentation(Id(), 0, 0, DisplayConnection.DisplayPort)
        };
        var next = new[]
        {
            Presentation(null, 0, 0, DisplayConnection.DisplayPort),
            Presentation(null, 0, 0, DisplayConnection.DisplayPort)
        };

        CollectionAssert.AreEqual(new[] { -1, -1 },
            DisplayVisualContinuity.MatchReusableIndices(existing, next).ToArray());
    }

    [TestMethod]
    public void Disconnected_monitor_is_removed_from_active_topology_and_retained_as_known()
    {
        var active = Id();
        var disconnected = Id();
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Entry(active, "Active", 0, 0, 1920, 1080, primary: true),
            Entry(disconnected, "Docked", 1920, 0, 1920, 1080)));

        var snapshot = Snapshot(Entry(active, "Active", 0, 0, 1920, 1080, primary: true));
        snapshot = snapshot with { KnownDisplays = [Known(active, "Active", true), Known(disconnected, "Docked", false)] };
        model.Update(snapshot);

        Assert.AreEqual(1, model.Displays.Count);
        Assert.IsTrue(model.KnownDisplays.Single(item => item.Identity == disconnected).IsAvailable == false);
    }

    [TestMethod]
    public void Pending_drag_changes_only_the_presentation_model_and_cancel_restores_discovery()
    {
        var identity = Id();
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Entry(identity, "Display", 0, 0, 1920, 1080, primary: true)));

        Assert.IsTrue(model.MovePending(identity, new(320, -120)));
        Assert.AreEqual(new DesktopPosition(320, -120), model.SelectedDisplay!.Position);
        Assert.IsTrue(model.HasPendingChanges);
        Assert.IsTrue(model.CanApplyPendingLayout);
        Assert.IsTrue(model.ExposePendingLayoutEditing);

        Assert.IsTrue(model.CancelPending());
        Assert.AreEqual(new DesktopPosition(0, 0), model.SelectedDisplay!.Position);
        Assert.IsFalse(model.HasPendingChanges);
    }

    [TestMethod]
    public void Selected_display_details_are_read_only_human_friendly_values()
    {
        var identity = Id();
        var entry = Entry(identity, "Portrait display", -1080, 120, 1080, 1920, primary: true,
            orientation: DisplayOrientation.PortraitFlipped) with
        {
            Wallpaper = new(@"C:\Wallpapers\mountain.jpg", null, "fixture", true,
                WallpaperRestoreState.Current, null)
        };
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(entry));

        var details = model.SelectedDetails!;

        Assert.AreEqual("1080 × 1920", details.Resolution);
        Assert.AreEqual("60 Hz", details.RefreshRate);
        Assert.AreEqual("Portrait (flipped)", details.Orientation);
        Assert.AreEqual("Active · Primary", details.Status);
        Assert.AreEqual("-1080, 120", details.Position);
        Assert.AreEqual(identity.ToString(), details.PersistentIdentity);
        Assert.AreEqual("mountain.jpg · Current", details.Wallpaper);
    }

    [TestMethod]
    public void Equivalent_snapshot_does_not_discard_pending_drag_or_trigger_update()
    {
        var identity = Id();
        var snapshot = Snapshot(Entry(identity, "Display", 0, 0, 1920, 1080, primary: true));
        var model = new DisplayTopologyViewModel();
        model.Update(snapshot);
        model.MovePending(identity, new(100, 100));

        Assert.IsFalse(model.Update(snapshot with { CapturedAt = snapshot.CapturedAt.AddMinutes(1) }));
        Assert.AreEqual(new DesktopPosition(100, 100), model.SelectedDisplay!.Position);
    }

    [TestMethod]
    public void Material_topology_change_discards_pending_layout()
    {
        var identity = Id();
        var model = new DisplayTopologyViewModel();
        model.Update(Snapshot(Entry(identity, "Display", 0, 0, 1920, 1080, primary: true)));
        model.MovePending(identity, new(100, 0));

        Assert.IsTrue(model.Update(Snapshot(
            Entry(identity, "Display", 0, 0, 2560, 1440, primary: true))));

        Assert.IsFalse(model.HasPendingChanges);
        Assert.AreEqual(new DesktopPosition(0, 0), model.SelectedDisplay!.Position);
    }

    [TestMethod]
    public void Profile_preview_uses_names_geometry_primary_and_disabled_members()
    {
        var primary = Id();
        var disabled = Id();
        var now = DateTimeOffset.UtcNow;
        var profile = new DisplayProfile(Guid.NewGuid(), "Work", [
            new(primary, true, true, new(0, 0), new(2560, 1440), new(180, 1), DisplayOrientation.Landscape),
            new(disabled, false, false, new(2560, 0), new(1080, 1920), new(60, 1), DisplayOrientation.Portrait)
        ], now, now);

        var preview = ProfilePresentation.CreatePreview(profile,
            [new(primary, "Samsung", true, IdentityConfidence.Exact),
             new(disabled, "Dell", false, IdentityConfidence.Strong)]);

        Assert.AreEqual(1, preview.EnabledCount);
        Assert.AreEqual("Samsung", preview.PrimaryName);
        Assert.AreEqual(1, preview.EnabledLayout.Count);
        Assert.IsFalse(preview.Displays.Single(item => item.Identity == disabled).Enabled);
    }

    [TestMethod]
    public void Current_profile_requires_a_complete_verified_identity_and_topology_match()
    {
        var identity = Id();
        var profile = Profile(identity);
        var current = new DisplayPresentation(identity, "Display", true, true, new(1920, 1080),
            new(60000, 1000), new(0, 0), DisplayOrientation.Landscape, DisplayConnection.DisplayPort, null, null);

        Assert.IsTrue(ProfilePresentation.MatchesCurrent(profile, [current]));
        Assert.IsFalse(ProfilePresentation.MatchesCurrent(profile, [current with { Position = new(10, 0) }]));
        Assert.IsFalse(ProfilePresentation.MatchesCurrent(profile, [current with { Identity = null }]));
    }

    [TestMethod]
    public void Wallpaper_only_warning_is_not_surfaced_as_a_profile_warning()
    {
        var warning = "Unresolved: 0 attached wallpaper monitors match device evidence.";
        var entry = Entry(Id(), "Display", 0, 0, 1920, 1080, primary: true) with
        {
            Wallpaper = new(null, null, "fixture", true, WallpaperRestoreState.Unavailable, warning)
        };

        var warnings = PageWarningPresenter.Create(new(DateTimeOffset.UtcNow, [entry], [warning]));

        Assert.AreEqual(0, warnings.Profiles.Count);
        Assert.AreEqual(0, warnings.Displays.Count);
        Assert.AreEqual("Wallpaper information is temporarily unavailable for one or more displays.",
            warnings.Wallpapers.Single());
    }

    [TestMethod]
    public void Resolved_snapshot_removes_stale_wallpaper_warning()
    {
        var entry = Entry(Id(), "Display", 0, 0, 1920, 1080, primary: true);
        var transient = entry with
        {
            Wallpaper = new(null, null, "fixture", true, WallpaperRestoreState.Unavailable, "temporary mapping detail")
        };
        Assert.AreEqual(1, PageWarningPresenter.Create(Snapshot(transient)).Wallpapers.Count);

        var resolved = entry with
        {
            Wallpaper = new(@"C:\Wallpapers\resolved.jpg", null, "fixture", true, WallpaperRestoreState.Current, null)
        };

        Assert.AreEqual(0, PageWarningPresenter.Create(Snapshot(resolved)).Wallpapers.Count);
    }

    [TestMethod]
    public void Spotlight_warning_explains_the_windows_setting_and_picture_requirement()
    {
        var entry = Entry(Id(), "Display", 0, 0, 1920, 1080, primary: true) with
        {
            Wallpaper = new(null, null, "fixture", true, WallpaperRestoreState.ExternallyManaged,
                "Wallpaper is managed externally.", WallpaperDesktopState.Spotlight)
        };

        var presentation = PageWarningPresenter.Create(Snapshot(entry));
        var warning = presentation.Wallpapers.Single();

        Assert.AreEqual("Windows Spotlight", presentation.WallpaperTitle);
        StringAssert.Contains(warning, "Picture");
        StringAssert.Contains(warning, "saved wallpapers are safe");
        Assert.IsTrue(presentation.ShowWallpaperSettingsLink);
        Assert.IsFalse(presentation.ShowWallpaperRestoreAction);
    }

    [TestMethod]
    public void Duplicated_picture_after_spotlight_offers_explicit_saved_wallpaper_restore()
    {
        var firstId = Id();
        var secondId = Id();
        var now = DateTimeOffset.Parse("2026-09-20T10:00:00Z");
        var first = Entry(firstId, "First", 0, 0, 1920, 1080, primary: true) with
        {
            Wallpaper = new(@"C:\Wallpapers\shared.jpg",
                new(firstId, @"C:\Wallpapers\first.jpg", now, now, null), "fixture", true,
                WallpaperRestoreState.Preserved, null, WallpaperDesktopState.Picture)
        };
        var second = Entry(secondId, "Second", 1920, 0, 1920, 1080) with
        {
            Wallpaper = new(@"C:\Wallpapers\shared.jpg",
                new(secondId, @"C:\Wallpapers\second.jpg", now, now, null), "fixture", true,
                WallpaperRestoreState.Preserved, null, WallpaperDesktopState.Picture)
        };

        var presentation = PageWarningPresenter.Create(Snapshot(first, second));

        Assert.IsTrue(presentation.ShowWallpaperRestoreAction);
        Assert.IsFalse(presentation.ShowWallpaperSettingsLink);
        StringAssert.Contains(presentation.Wallpapers.Single(), "saved per-display wallpapers");
    }

    [TestMethod]
    public void Intentional_shared_saved_picture_does_not_offer_restore()
    {
        var firstId = Id();
        var secondId = Id();
        var now = DateTimeOffset.Parse("2026-09-20T10:00:00Z");
        const string shared = @"C:\Wallpapers\shared.jpg";
        var first = Entry(firstId, "First", 0, 0, 1920, 1080, primary: true) with
        {
            Wallpaper = new(shared, new(firstId, shared, now, now, null), "fixture", true,
                WallpaperRestoreState.Current, null, WallpaperDesktopState.Picture)
        };
        var second = Entry(secondId, "Second", 1920, 0, 1920, 1080) with
        {
            Wallpaper = new(shared, new(secondId, shared, now, now, null), "fixture", true,
                WallpaperRestoreState.Current, null, WallpaperDesktopState.Picture)
        };

        var presentation = PageWarningPresenter.Create(Snapshot(first, second));

        Assert.IsFalse(presentation.ShowWallpaperRestoreAction);
        Assert.AreEqual(0, presentation.Wallpapers.Count);
    }

    [DataTestMethod]
    [DataRow(WallpaperDesktopState.Slideshow, "Slideshow")]
    [DataRow(WallpaperDesktopState.Spotlight, "Windows Spotlight")]
    [DataRow(WallpaperDesktopState.SolidColor, "Solid color")]
    [DataRow(WallpaperDesktopState.Span, "Span")]
    [DataRow(WallpaperDesktopState.Disabled, "Background images disabled")]
    [DataRow(WallpaperDesktopState.RemoteSession, "Remote session")]
    [DataRow(WallpaperDesktopState.Unknown, "Picture mode required")]
    public void Every_non_picture_mode_has_specific_guidance_and_background_settings_action(
        WallpaperDesktopState state, string expected)
    {
        var entry = Entry(Id(), "Display", 0, 0, 1920, 1080, primary: true) with
        {
            Wallpaper = new(null, null, "fixture", true, WallpaperRestoreState.ExternallyManaged,
                null, state)
        };

        var presentation = PageWarningPresenter.Create(Snapshot(entry));

        Assert.AreEqual(expected, presentation.WallpaperTitle);
        StringAssert.Contains(presentation.Wallpapers.Single(), "Picture");
        StringAssert.Contains(presentation.Wallpapers.Single(), "saved wallpapers are safe");
        Assert.IsTrue(presentation.ShowWallpaperSettingsLink);
    }

    [TestMethod]
    public void Picture_mapping_warning_does_not_offer_background_settings_link()
    {
        var entry = Entry(Id(), "Display", 0, 0, 1920, 1080, primary: true) with
        {
            Wallpaper = new(null, null, "fixture", true, WallpaperRestoreState.Unavailable,
                "Wallpaper mapping is temporarily unavailable.", WallpaperDesktopState.Picture)
        };

        Assert.IsFalse(PageWarningPresenter.Create(Snapshot(entry)).ShowWallpaperSettingsLink);
    }

    [TestMethod]
    public void Duplicate_wallpaper_warnings_are_deduplicated_and_sanitized()
    {
        const string raw = "Unresolved: 2 attached wallpaper monitors match device evidence.";
        var first = Entry(Id(), "First", 0, 0, 1920, 1080, primary: true) with
        {
            Wallpaper = new(null, null, "fixture", true, WallpaperRestoreState.Unavailable, raw)
        };
        var second = Entry(Id(), "Second", 1920, 0, 1920, 1080) with
        {
            Wallpaper = new(null, null, "fixture", true, WallpaperRestoreState.Unavailable, raw)
        };

        var warnings = PageWarningPresenter.Create(new(DateTimeOffset.UtcNow, [first, second], [raw, raw]));

        Assert.AreEqual(1, warnings.Wallpapers.Count);
        Assert.IsFalse(warnings.Wallpapers.Single().Contains("attached wallpaper monitors", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Profile_blocking_identity_warning_remains_visible()
    {
        var entry = Entry(Id(), "Ambiguous", 0, 0, 1920, 1080, primary: true) with
        {
            Identity = new(null, IdentityResult.Ambiguous, IdentityConfidence.Ambiguous, "fixture", [])
        };

        var warnings = PageWarningPresenter.Create(Snapshot(entry));

        Assert.AreEqual(1, warnings.Profiles.Count);
        StringAssert.Contains(warnings.Profiles.Single(), "trusted persistent identity");
    }

    [TestMethod]
    public async Task Profile_page_routes_apply_through_shared_command_service()
    {
        var profile = Profile(Id());
        var service = new Profiles(profile);
        var model = new ProfilesViewModel(service, new ProfileCommandService(service));
        await model.LoadAsync([], []);

        var outcome = await model.ApplyAsync(profile.Id);

        Assert.IsTrue(outcome.Result!.Succeeded);
        Assert.AreEqual(1, service.ApplyCalls);
        Assert.AreEqual(profile.Id, model.LastAppliedProfileId);
    }

    [TestMethod]
    public async Task Profile_preview_state_changes_only_when_visible_profile_or_wallpaper_state_changes()
    {
        var identity = Id();
        var profile = Profile(identity);
        var service = new Profiles(profile);
        var model = new ProfilesViewModel(service, new ProfileCommandService(service));
        var current = new DisplayPresentation(identity, "Display", true, true, new(1920, 1080),
            new(60, 1), new(0, 0), DisplayOrientation.Landscape, DisplayConnection.DisplayPort, null, null)
        {
            CurrentWallpaperPath = @"C:\Fixtures\first.jpg"
        };

        Assert.IsTrue(await model.LoadAsync([], [current]));
        var revision = model.Revision;
        Assert.IsFalse(await model.LoadAsync([], [current with { }]));
        Assert.AreEqual(revision, model.Revision);

        Assert.IsTrue(await model.LoadAsync([], [current with
        {
            CurrentWallpaperPath = @"C:\Fixtures\second.jpg"
        }]));
        Assert.AreEqual(revision + 1, model.Revision);
    }

    private static DisplayIdentity Id() => DisplayIdentity.Create();

    private static DisplayPresentation Presentation(DisplayIdentity? identity, int x, int y,
        DisplayConnection connection) => new(identity, "Monitor", true, false, new(1920, 1080),
            new(60, 1), new(x, y), DisplayOrientation.Landscape, connection, null, null)
        { DetectedName = "Monitor" };

    private static DisplayEntry Entry(DisplayIdentity identity, string name, int x, int y, uint width, uint height,
        bool primary = false, DisplayOrientation orientation = DisplayOrientation.Landscape)
    {
        var detected = new DetectedDisplay(identity.Value.GetHashCode(), name, "transient", true, primary,
            new(width, height), new(60, 1), new(x, y), orientation, DisplayConnection.DisplayPort, null, null);
        return new(detected, [])
        {
            Identity = new(identity, IdentityResult.Matched, IdentityConfidence.Exact, "fixture", [])
        };
    }

    private static DisplaySnapshot Snapshot(params DisplayEntry[] displays) =>
        new(DateTimeOffset.UtcNow, displays, []);

    private static KnownDisplayState Known(DisplayIdentity identity, string name, bool available)
    {
        var now = DateTimeOffset.UtcNow;
        return new(new(identity, name, new(), IdentityConfidence.Exact, now, now, null), available);
    }

    private static DisplayProfile Profile(DisplayIdentity identity)
    {
        var now = DateTimeOffset.UtcNow;
        return new(Guid.NewGuid(), "Profile", [new(identity, true, true, new(0, 0), new(1920, 1080),
            new(60, 1), DisplayOrientation.Landscape)], now, now);
    }

    private sealed class Profiles(DisplayProfile profile) : IDisplayProfileService
    {
        public int ApplyCalls;
        public Task<IReadOnlyList<DisplayProfile>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DisplayProfile>>([profile]);
        public Task<DisplayProfile> CaptureAsync(string name, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ProfileApplyResult> ApplyAsync(Guid id, CancellationToken cancellationToken = default)
        {
            ApplyCalls++;
            return Task.FromResult(new ProfileApplyResult(ProfileApplyStatus.Applied, ["verified"],
                FinalTopologyVerified: true));
        }
    }
}
