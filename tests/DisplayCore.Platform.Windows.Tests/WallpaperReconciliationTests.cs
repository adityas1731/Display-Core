using DisplayCore.Application.Displays;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Wallpapers;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class WallpaperReconciliationTests
{
    private static readonly DisplayIdentity A = DisplayIdentity.Create(), B = DisplayIdentity.Create(), C = DisplayIdentity.Create();
    private static DisplayEntry Entry(DisplayIdentity id, int enumeration = 1, IdentityConfidence confidence = IdentityConfidence.Exact,
        IdentityResult result = IdentityResult.Matched) => new(new(enumeration, "Endpoint", "monitor-" + id, true, false,
        new(1080, 1920), new(60, 1), new(0, 0), DisplayOrientation.Portrait, DisplayConnection.Hdmi, "ABC", "1234"), [])
    {
        Identity = new(id, result, confidence, "Fixture", []),
        IdentityEvidence = new() { Manufacturer = "ABC", Product = "1234", SerialNumber = id.ToString() },
        ConnectionEvidence = new(DisplayConnection.Hdmi, "monitor-" + id, "adapter", "luid", "DISPLAY1", 0, 1, 0)
    };

    private sealed class Clock : TimeProvider
    {
        public long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse("2026-09-05T12:00:00Z").AddSeconds(Seconds);
    }
    private sealed class Displays : IDisplayProvider
    {
        public DisplayEntry[] Entries = [Entry(A)];
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default) => Task.FromResult(new DisplaySnapshot(DateTimeOffset.UtcNow, Entries, []));
    }
    private sealed class Provider : IWallpaperProvider
    {
        public Dictionary<DisplayIdentity, string?> Paths = new() { [A] = @"C:\a.jpg", [B] = @"C:\b.jpg", [C] = @"C:\c.jpg" };
        public HashSet<string> Missing = [];
        public int Writes;
        public bool QueryFails, WriteFails, DelayApply, Unmapped, Transient, CanManage = true;
        public WallpaperDesktopState DesktopState = WallpaperDesktopState.Picture;
        public int TransientWriteFailures;
        public bool FileExists(string path) => !Missing.Contains(path);
        public Task<WallpaperInspection> InspectAsync(IReadOnlyList<DisplayEntry> displays, CancellationToken cancellationToken = default)
        {
            if (QueryFails) throw new WallpaperException("Query failure");
            return Task.FromResult(new WallpaperInspection(displays.Select(e => new WallpaperObservation(e.Display.EnumerationId,
                Transient ? WallpaperReadState.Transient
                    : Unmapped ? WallpaperReadState.Unmapped
                    : Paths[e.Identity!.Id!.Value] is null ? WallpaperReadState.NoImage : WallpaperReadState.Image,
                Transient ? null : Paths[e.Identity!.Id!.Value],
                Transient ? "Transient native monitor enumeration" : "Fixture device relationship",
                Transient ? "Wallpaper monitor mapping is temporarily unavailable." : null)).ToArray(), "Fill", CanManage,
                CanManage ? null : $"Windows is managing {DesktopState}.", DesktopState));
        }
        public Task ApplyExplicitAsync(DisplayEntry display, string path, CancellationToken cancellationToken = default)
        {
            Writes++;
            if (TransientWriteFailures > 0)
            {
                TransientWriteFailures--;
                throw new WallpaperTransientException("Wallpaper monitor mapping is temporarily unavailable.");
            }
            if (WriteFails) throw new WallpaperException("Write failure");
            if (!DelayApply) Paths[display.Identity!.Id!.Value] = path;
            return Task.CompletedTask;
        }
    }
    private sealed class Store : IWallpaperStore, IWallpaperStoreSession
    {
        public WallpaperAssignment[] Items = [];
        public bool FailSave;
        public int Saves;
        public IReadOnlyList<WallpaperAssignment> Assignments => Items;
        public Task<IWallpaperStoreSession> OpenAsync(CancellationToken cancellationToken = default) => Task.FromResult<IWallpaperStoreSession>(this);
        public Task SaveAsync(IReadOnlyList<WallpaperAssignment> assignments, CancellationToken cancellationToken = default)
        {
            if (FailSave) throw new WallpaperException("Save failed");
            Items = assignments.ToArray(); Saves++; return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class Decisions : IWallpaperDecisionSink
    {
        public List<WallpaperDecision> Items { get; } = [];
        public void Write(WallpaperDecision decision) => Items.Add(decision);
    }
    private sealed class Rig
    {
        public Clock Time = new(); public Displays Displays = new(); public Provider Provider = new(); public Store Store = new();
        public Decisions Decisions = new();
        public WallpaperReconciliationService Engine;
        public Rig() => Engine = new(Displays, Provider, Store, Time, Decisions);
        public async Task<DisplaySnapshot> Tick(int seconds = 3) { Time.Seconds += seconds; return await Engine.GetDisplaysAsync(); }
        public async Task Capture() { for (var i = 0; i < 7; i++) await Tick(); }
    }

    [TestMethod]
    public async Task First_capture_waits_for_stable_topology_and_repeat_performs_no_write_or_save()
    {
        var r = new Rig();
        Assert.AreEqual(WallpaperRestoreState.Settling, (await r.Tick()).Displays[0].Wallpaper!.RestoreState);
        Assert.AreEqual(0, r.Store.Items.Length);
        for (var i = 0; i < 5; i++) await r.Tick();
        var captured = await r.Tick();
        Assert.AreEqual(@"C:\a.jpg", captured.Displays[0].Wallpaper!.Saved!.Path);
        await r.Tick(); Assert.AreEqual(1, r.Store.Saves); Assert.AreEqual(0, r.Provider.Writes);
    }

    [TestMethod]
    public async Task Correlated_serialless_internal_panel_identity_is_eligible_for_wallpaper_capture()
    {
        var evidence = new DisplayIdentityEvidence
        {
            Manufacturer = "LEN", Product = "40A6", DeviceInstanceId = "panel-device",
            ContainerId = "machine-container", EdidHash = "EDID-HASH",
            HardwareIds = ["MONITOR\\LEN40A6"], IsInternal = true, MonitorPathCorrelated = true
        };
        var display = new DetectedDisplay(1, "Internal panel", "panel-path", true, true,
            new(2560, 1600), new(60, 1), new(0, 0), DisplayOrientation.Landscape,
            DisplayConnection.Internal, "LEN", "40A6");
        var connection = new DisplayConnectionEvidence(DisplayConnection.Internal, "panel-path", "adapter-path",
            "target-luid", "DISPLAY1", 0, 0, 0);
        var reconciliation = new DisplayIdentityMatcher().Reconcile(
            [new DisplayObservation(display, evidence, connection)], [], DateTimeOffset.UtcNow);
        var resolution = reconciliation.Resolutions.Single();
        var id = resolution.Id!.Value;
        var entry = new DisplayEntry(display, [])
        {
            IdentityEvidence = evidence, ConnectionEvidence = connection, Identity = resolution
        };
        var r = new Rig();
        r.Displays.Entries = [entry];
        r.Provider.Paths = new() { [id] = @"C:\panel.jpg" };

        await r.Capture();

        Assert.AreEqual(IdentityConfidence.Strong, resolution.Confidence);
        Assert.AreEqual(@"C:\panel.jpg", r.Store.Items.Single().Path);
    }

    [TestMethod]
    public async Task Stable_manual_change_captures_new_intent_without_restoring_old_image()
    {
        var r = new Rig(); await r.Capture(); r.Provider.Paths[A] = @"C:\manual.jpg";
        Assert.AreEqual(WallpaperRestoreState.Candidate, (await r.Tick()).Displays[0].Wallpaper!.RestoreState);
        await r.Tick(); Assert.AreEqual(@"C:\a.jpg", r.Store.Items[0].Path, "Rapid repeated callbacks are not enough evidence.");
        await r.Tick();
        Assert.AreEqual(@"C:\manual.jpg", r.Store.Items[0].Path); Assert.AreEqual(0, r.Provider.Writes);
    }

    [TestMethod]
    public async Task Three_displays_preserve_cross_display_duplicates_through_disconnect_and_reconnect()
    {
        var r = new Rig(); r.Displays.Entries = [Entry(A), Entry(B, 2), Entry(C, 3)]; await r.Capture();
        r.Displays.Entries = [Entry(A), Entry(C, 3)]; r.Provider.Paths[A] = @"C:\b.jpg";
        for (var i = 0; i < 7; i++) await r.Tick();
        Assert.AreEqual(@"C:\b.jpg", r.Provider.Paths[A]); Assert.AreEqual(3, r.Store.Items.Length);
        Assert.AreEqual(@"C:\a.jpg", r.Store.Items.Single(item => item.DisplayId == A).Path,
            "A path already trusted for another display is not attributable manual intent.");
        r.Provider.Paths[B] = @"C:\wrong.jpg"; r.Displays.Entries = [Entry(C, 9), Entry(B, 8), Entry(A, 7)];
        DisplaySnapshot confirmed = null!;
        for (var i = 0; i < 7; i++) confirmed = await r.Tick();
        Assert.AreEqual(@"C:\wrong.jpg", r.Provider.Paths[B]); Assert.AreEqual(@"C:\c.jpg", r.Provider.Paths[C]);
        Assert.AreEqual(@"C:\wrong.jpg", r.Store.Items.Single(item => item.DisplayId == B).Path,
            "A unique stable Picture observation remains eligible for confirmation.");
        Assert.AreEqual(0, r.Provider.Writes); Assert.AreEqual(3, confirmed.Displays.Count);
    }

    [TestMethod]
    public async Task Enumeration_order_alone_is_not_a_topology_change_or_assignment_key()
    {
        var r = new Rig(); await r.Capture(); r.Displays.Entries = [Entry(A, 99)]; r.Provider.Paths[A] = @"C:\manual.jpg";
        await r.Tick(); await r.Tick(); await r.Tick(); Assert.AreEqual(@"C:\manual.jpg", r.Store.Items[0].Path);
    }

    [TestMethod]
    public async Task Changed_topology_defers_capture_then_accepts_external_wallpaper_without_mutation()
    {
        var r = new Rig(); await r.Capture();
        r.Displays.Entries = [Entry(A) with { ConnectionEvidence = new(DisplayConnection.DisplayPort, "new-path", "new-adapter", "new-luid", "DISPLAY42", 23, 99, 1) }];
        r.Provider.Paths[A] = @"C:\wrong.jpg";
        for (var i = 0; i < 7; i++) await r.Tick();
        Assert.AreEqual(@"C:\wrong.jpg", r.Provider.Paths[A]);
        Assert.AreEqual(@"C:\wrong.jpg", r.Store.Items.Single().Path);
        Assert.AreEqual(0, r.Provider.Writes);
    }

    [TestMethod]
    public async Task Resume_transient_mapping_is_retried_then_external_state_is_observed()
    {
        var r = new Rig();
        await r.Capture();
        r.Provider.Paths[A] = @"C:\old-windows.jpg";
        r.Provider.Transient = true;
        r.Engine.BeginConnectionTransition();

        var transient = await r.Tick(0);

        Assert.AreEqual(WallpaperRestoreState.Pending, transient.Displays[0].Wallpaper!.RestoreState);
        Assert.IsNull(transient.Displays[0].Wallpaper!.Warning,
            "Transient retries must not immediately create a user-facing error.");
        Assert.AreEqual(0, r.Provider.Writes);

        r.Provider.Transient = false;
        for (var i = 0; i < 12; i++) await r.Tick(1);

        Assert.AreEqual(@"C:\old-windows.jpg", r.Provider.Paths[A]);
        Assert.AreEqual(0, r.Provider.Writes);
        Assert.AreEqual(@"C:\old-windows.jpg", r.Store.Items.Single().Path);
    }

    [TestMethod]
    public async Task Final_bounded_attempt_exposes_one_structured_transient_warning()
    {
        var r = new Rig();
        await r.Capture();
        r.Provider.Transient = true;
        r.Engine.BeginConnectionTransition();
        Assert.AreEqual(0, (await r.Tick(0)).Warnings.Count);

        r.Engine.ExposeTransientWarnings();
        var exhausted = await r.Tick(1);

        Assert.AreEqual(WallpaperRestoreState.Pending, exhausted.Displays[0].Wallpaper!.RestoreState);
        Assert.AreEqual(1, exhausted.Warnings.Count(warning =>
            warning.Contains("temporarily unavailable", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(0, r.Provider.Writes);
    }

    [TestMethod]
    public async Task Reconciliation_never_invokes_the_explicit_mutation_boundary()
    {
        var r = new Rig();
        await r.Capture();
        r.Engine = new(r.Displays, r.Provider, r.Store, r.Time, r.Decisions);
        r.Provider.Paths[A] = @"C:\wrong.jpg";
        r.Provider.WriteFails = true;

        for (var i = 0; i < 7; i++) await r.Tick();

        Assert.AreEqual(@"C:\wrong.jpg", r.Provider.Paths[A]);
        Assert.AreEqual(@"C:\wrong.jpg", r.Store.Items.Single().Path);
        Assert.AreEqual(0, r.Provider.Writes);
    }

    [TestMethod]
    public async Task First_confident_mapping_observes_without_restoring_before_topology_is_settled()
    {
        var r = new Rig(); await r.Capture();
        r.Engine = new(r.Displays, r.Provider, r.Store, r.Time, r.Decisions);
        r.Provider.Paths[A] = @"C:\wrong.jpg";
        r.Provider.Unmapped = true;

        await r.Tick(0);
        Assert.AreEqual(0, r.Provider.Writes);
        r.Provider.Unmapped = false;
        for (var i = 0; i < 12; i++) await r.Tick(1);

        Assert.AreEqual(0, r.Provider.Writes);
        Assert.AreEqual(@"C:\wrong.jpg", r.Provider.Paths[A]);
        Assert.AreEqual(@"C:\wrong.jpg", r.Store.Items.Single().Path);
        Assert.IsFalse(r.Decisions.Items.Any(item => item.Action.Contains("SetWallpaper", StringComparison.Ordinal)));
    }

    [DataTestMethod]
    [DataRow(IdentityConfidence.Ambiguous, IdentityResult.Ambiguous)]
    [DataRow(IdentityConfidence.Probable, IdentityResult.Matched)]
    [DataRow(IdentityConfidence.Insufficient, IdentityResult.New)]
    [DataRow(IdentityConfidence.Exact, IdentityResult.Unavailable)]
    public async Task Untrusted_identity_never_captures_or_restores(IdentityConfidence confidence, IdentityResult result)
    {
        var r = new Rig(); r.Displays.Entries = [Entry(A, confidence: confidence, result: result)]; await r.Capture();
        Assert.AreEqual(0, r.Store.Items.Length); Assert.AreEqual(0, r.Provider.Writes);
        r.Displays.Entries = [Entry(A)]; await r.Capture();
        r.Displays.Entries = [Entry(A, confidence: confidence, result: result)]; r.Provider.Paths[A] = @"C:\wrong.jpg";
        await r.Capture(); Assert.AreEqual(@"C:\a.jpg", r.Store.Items[0].Path); Assert.AreEqual(0, r.Provider.Writes);
    }

    [TestMethod]
    public async Task Missing_stale_file_does_not_override_an_accessible_external_wallpaper()
    {
        var r = new Rig(); await r.Capture(); r.Provider.Missing.Add(@"C:\a.jpg"); r.Provider.Paths[A] = @"C:\other.jpg";
        for (var i = 0; i < 7; i++) await r.Tick();
        Assert.AreEqual(0, r.Provider.Writes); Assert.AreEqual(@"C:\other.jpg", r.Store.Items[0].Path);
    }

    [TestMethod]
    public async Task Query_failure_recovers_into_observation_without_reasserting_old_intent()
    {
        var r = new Rig(); await r.Capture(); r.Provider.QueryFails = true;
        var failed = await r.Tick(); Assert.AreEqual(1, failed.Displays.Count); Assert.IsTrue(failed.Warnings.Any());
        r.Provider.QueryFails = false; r.Provider.Paths[A] = @"C:\wrong.jpg";
        await r.Capture();
        Assert.AreEqual(@"C:\wrong.jpg", r.Provider.Paths[A]);
        Assert.AreEqual(@"C:\wrong.jpg", r.Store.Items.Single().Path);
        Assert.AreEqual(0, r.Provider.Writes);
    }

    [TestMethod]
    public async Task Passive_reconciliation_does_not_enter_an_apply_retry_loop()
    {
        var r = new Rig(); await r.Capture(); r.Engine = new(r.Displays, r.Provider, r.Store, r.Time);
        r.Provider.Paths[A] = @"C:\wrong.jpg"; r.Provider.WriteFails = true; await r.Capture();
        for (var i = 0; i < 8; i++) await r.Tick();
        Assert.AreEqual(0, r.Provider.Writes); Assert.AreEqual(@"C:\wrong.jpg", r.Store.Items[0].Path);
    }

    [TestMethod]
    public async Task Repeated_notifications_capture_external_change_without_any_native_write()
    {
        var r = new Rig(); await r.Capture(); r.Engine = new(r.Displays, r.Provider, r.Store, r.Time);
        r.Provider.Paths[A] = @"C:\wrong.jpg"; r.Provider.DelayApply = true; await r.Capture();
        for (var i = 0; i < 5; i++) await r.Tick();
        Assert.AreEqual(0, r.Provider.Writes); Assert.AreEqual(@"C:\wrong.jpg", r.Store.Items[0].Path);
        Assert.AreEqual(WallpaperRestoreState.Current, (await r.Tick()).Displays[0].Wallpaper!.RestoreState);
    }

    [TestMethod]
    public async Task Restart_with_already_correct_wallpaper_makes_no_write()
    {
        var r = new Rig(); await r.Capture(); r.Engine = new(r.Displays, r.Provider, r.Store, r.Time); await r.Capture();
        Assert.AreEqual(0, r.Provider.Writes); Assert.AreEqual(A, r.Store.Items[0].DisplayId);
    }

    [TestMethod]
    public async Task Failed_save_does_not_publish_unpersisted_assignment()
    {
        var r = new Rig(); r.Store.FailSave = true;
        DisplaySnapshot result = null!;
        for (var i = 0; i < 7; i++) result = await r.Tick();
        Assert.AreEqual(WallpaperRestoreState.Unavailable, result.Displays[0].Wallpaper!.RestoreState);
        Assert.IsNull(result.Displays[0].Wallpaper!.Saved); Assert.AreEqual(0, r.Store.Items.Length);
    }

    [TestMethod]
    public async Task Ambiguous_mapping_blocks_both_capture_and_restore()
    {
        var r = new Rig(); r.Provider.Unmapped = true; await r.Capture(); Assert.AreEqual(0, r.Store.Items.Length);
        r.Provider.Unmapped = false; await r.Tick(); r.Provider.Unmapped = true; r.Provider.Paths[A] = @"C:\wrong.jpg";
        r.Engine = new(r.Displays, r.Provider, r.Store, r.Time); await r.Capture(); Assert.AreEqual(0, r.Provider.Writes);
    }

    [TestMethod]
    public async Task Solid_color_observation_records_no_image_choice_without_global_mutation()
    {
        var r = new Rig(); r.Provider.Paths[A] = null; await r.Capture(); Assert.AreEqual(0, r.Store.Items.Length);
        r.Provider.Paths[A] = @"C:\a.jpg"; await r.Tick(); await r.Tick(); await r.Tick();
        r.Provider.Paths[A] = null; await r.Tick(); await r.Tick(); await r.Tick();
        Assert.IsNull(r.Store.Items[0].Path); r.Engine = new(r.Displays, r.Provider, r.Store, r.Time); await r.Capture();
        Assert.AreEqual(0, r.Provider.Writes);
    }

    [TestMethod]
    public async Task Late_common_external_wallpaper_preserves_distinct_per_display_history()
    {
        var r = new Rig();
        r.Displays.Entries = [Entry(A), Entry(B, 2), Entry(C, 3)];
        await r.Capture();

        r.Displays.Entries = [Entry(A), Entry(C, 3)];
        await r.Tick();
        r.Provider.Paths[B] = @"C:\a.jpg";
        r.Provider.Paths[C] = @"C:\a.jpg";
        r.Displays.Entries = [Entry(A, 7), Entry(B, 8), Entry(C, 9)];
        for (var i = 0; i < 7; i++) await r.Tick();

        Assert.AreEqual(@"C:\b.jpg", r.Store.Items.Single(item => item.DisplayId == B).Path);
        Assert.AreEqual(@"C:\c.jpg", r.Store.Items.Single(item => item.DisplayId == C).Path);
        Assert.AreEqual(@"C:\a.jpg", r.Provider.Paths[B]);
        Assert.AreEqual(@"C:\a.jpg", r.Provider.Paths[C]);
        Assert.AreEqual(0, r.Provider.Writes);
        Assert.IsTrue(r.Decisions.Items.Any(item => item.Action == "Preserve" && item.CurrentPath == @"C:\a.jpg"));
    }

    [TestMethod]
    public async Task Stable_single_display_manual_candidate_updates_only_that_assignment()
    {
        var r = new Rig();
        r.Displays.Entries = [Entry(A), Entry(B, 2), Entry(C, 3)];
        await r.Capture();
        r.Provider.Paths[B] = @"C:\new.jpg";

        Assert.AreEqual(WallpaperRestoreState.Candidate,
            (await r.Tick()).Displays.Single(entry => entry.Identity!.Id == B).Wallpaper!.RestoreState);
        await r.Tick(); await r.Tick();

        Assert.AreEqual(@"C:\a.jpg", r.Store.Items.Single(item => item.DisplayId == A).Path);
        Assert.AreEqual(@"C:\new.jpg", r.Store.Items.Single(item => item.DisplayId == B).Path);
        Assert.AreEqual(@"C:\c.jpg", r.Store.Items.Single(item => item.DisplayId == C).Path);
        Assert.AreEqual(0, r.Provider.Writes);
    }

    [TestMethod]
    public async Task Correlated_duplicate_divergence_is_observed_without_corrupting_history()
    {
        var r = new Rig();
        r.Displays.Entries = [Entry(A), Entry(B, 2), Entry(C, 3)];
        await r.Capture();
        r.Engine = new(r.Displays, r.Provider, r.Store, r.Time, r.Decisions);
        r.Provider.Paths[B] = @"C:\a.jpg";
        r.Provider.Paths[C] = @"C:\a.jpg";
        r.Provider.DelayApply = true;

        for (var i = 0; i < 10; i++) await r.Tick();

        Assert.AreEqual(0, r.Provider.Writes);
        Assert.AreEqual(@"C:\b.jpg", r.Store.Items.Single(item => item.DisplayId == B).Path);
        Assert.AreEqual(@"C:\c.jpg", r.Store.Items.Single(item => item.DisplayId == C).Path);
    }

    [TestMethod]
    public async Task Profile_transition_duplicate_picture_paths_preserve_existing_assignments()
    {
        var r = new Rig();
        r.Displays.Entries = [Entry(A), Entry(B, 2), Entry(C, 3)];
        await r.Capture();
        r.Provider.Paths[B] = r.Provider.Paths[C] = @"C:\a.jpg";

        r.Engine.BeginProfileTransition();
        for (var i = 0; i < 10; i++) await r.Tick();

        Assert.AreEqual(@"C:\a.jpg", r.Store.Items.Single(item => item.DisplayId == A).Path);
        Assert.AreEqual(@"C:\b.jpg", r.Store.Items.Single(item => item.DisplayId == B).Path);
        Assert.AreEqual(@"C:\c.jpg", r.Store.Items.Single(item => item.DisplayId == C).Path);
        Assert.AreEqual(0, r.Provider.Writes);
    }

    [TestMethod]
    public async Task New_display_without_history_can_capture_initial_picture_after_existing_history_is_preserved()
    {
        var r = new Rig();
        await r.Capture();
        r.Displays.Entries = [Entry(A), Entry(B, 2)];

        for (var i = 0; i < 7; i++) await r.Tick();

        Assert.AreEqual(@"C:\a.jpg", r.Store.Items.Single(item => item.DisplayId == A).Path);
        Assert.AreEqual(@"C:\b.jpg", r.Store.Items.Single(item => item.DisplayId == B).Path);
        Assert.AreEqual(0, r.Provider.Writes);
    }

    [TestMethod]
    public async Task Unsupported_global_mode_is_diagnostic_only()
    {
        var r = new Rig(); r.Provider.CanManage = false; r.Provider.DesktopState = WallpaperDesktopState.Spotlight;
        await r.Capture();
        Assert.AreEqual(0, r.Store.Items.Length); Assert.AreEqual(0, r.Provider.Writes);
        Assert.AreEqual(WallpaperRestoreState.ExternallyManaged,
            (await r.Tick()).Displays.Single().Wallpaper!.RestoreState);
    }

    [DataTestMethod]
    [DataRow(WallpaperDesktopState.Slideshow)]
    [DataRow(WallpaperDesktopState.Spotlight)]
    public async Task Passive_refresh_preserves_windows_managed_mode_and_stale_history(WallpaperDesktopState desktopState)
    {
        var r = new Rig();
        await r.Capture();
        var remembered = r.Store.Items.Single().Path;
        r.Provider.CanManage = false;
        r.Provider.DesktopState = desktopState;
        r.Provider.Paths[A] = @"C:\windows-managed.jpg";

        for (var i = 0; i < 12; i++)
            Assert.AreEqual(WallpaperRestoreState.ExternallyManaged,
                (await r.Tick()).Displays.Single().Wallpaper!.RestoreState);

        Assert.AreEqual(@"C:\windows-managed.jpg", r.Provider.Paths[A]);
        Assert.AreEqual(remembered, r.Store.Items.Single().Path);
        Assert.AreEqual(0, r.Provider.Writes);
    }

    [TestMethod]
    public async Task Global_spotlight_mode_never_partially_restores_per_monitor_history()
    {
        var r = new Rig();
        r.Displays.Entries = [Entry(A), Entry(B, 2), Entry(C, 3)];
        await r.Capture();
        var remembered = r.Store.Items.ToDictionary(item => item.DisplayId, item => item.Path);
        r.Provider.CanManage = false;
        r.Provider.DesktopState = WallpaperDesktopState.Spotlight;
        r.Provider.Paths[A] = r.Provider.Paths[B] = r.Provider.Paths[C] = @"C:\spotlight.jpg";

        for (var i = 0; i < 12; i++) await r.Tick();

        Assert.AreEqual(0, r.Provider.Writes);
        CollectionAssert.AreEquivalent(remembered.Select(pair => $"{pair.Key}:{pair.Value}").ToArray(),
            r.Store.Items.Select(item => $"{item.DisplayId}:{item.Path}").ToArray());
        Assert.IsTrue(r.Provider.Paths.Values.All(path => path == @"C:\spotlight.jpg"));
    }

    [DataTestMethod]
    [DataRow(WallpaperDesktopState.Slideshow)]
    [DataRow(WallpaperDesktopState.Spotlight)]
    public async Task Profile_transition_preserves_global_windows_managed_mode(WallpaperDesktopState desktopState)
    {
        var r = new Rig();
        await r.Capture();
        var remembered = r.Store.Items.Single().Path;
        r.Provider.CanManage = false;
        r.Provider.DesktopState = desktopState;
        r.Provider.Paths[A] = @"C:\windows-managed.jpg";

        r.Engine.BeginProfileTransition();
        for (var i = 0; i < 8; i++)
            Assert.AreEqual(WallpaperRestoreState.ExternallyManaged,
                (await r.Tick()).Displays.Single().Wallpaper!.RestoreState);

        Assert.AreEqual(@"C:\windows-managed.jpg", r.Provider.Paths[A]);
        Assert.AreEqual(remembered, r.Store.Items.Single().Path,
            "History is retained but is no longer authority to overwrite Windows.");
        Assert.AreEqual(0, r.Provider.Writes);
    }

    [TestMethod]
    public async Task Explicit_apply_notification_does_not_create_a_passive_restore_loop()
    {
        var r = new Rig();
        await r.Capture();
        await r.Provider.ApplyExplicitAsync(r.Displays.Entries.Single(), @"C:\explicit.jpg");

        for (var i = 0; i < 10; i++) await r.Tick();

        Assert.AreEqual(1, r.Provider.Writes);
        Assert.AreEqual(@"C:\explicit.jpg", r.Provider.Paths[A]);
        Assert.AreEqual(@"C:\explicit.jpg", r.Store.Items.Single().Path);
    }
}
