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
                Transient ? "Wallpaper monitor mapping is temporarily unavailable." : null)).ToArray(), "Fill", CanManage));
        }
        public Task ApplyAsync(DisplayEntry display, string path, CancellationToken cancellationToken = default)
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
    public async Task Stable_manual_change_captures_new_intent_without_restoring_old_image()
    {
        var r = new Rig(); await r.Capture(); r.Provider.Paths[A] = @"C:\manual.jpg";
        Assert.AreEqual(WallpaperRestoreState.Candidate, (await r.Tick()).Displays[0].Wallpaper!.RestoreState);
        await r.Tick(); Assert.AreEqual(@"C:\a.jpg", r.Store.Items[0].Path, "Rapid repeated callbacks are not enough evidence.");
        await r.Tick();
        Assert.AreEqual(@"C:\manual.jpg", r.Store.Items[0].Path); Assert.AreEqual(0, r.Provider.Writes);
    }

    [TestMethod]
    public async Task Three_displays_disconnect_shuffle_return_and_confirm_independent_assignments()
    {
        var r = new Rig(); r.Displays.Entries = [Entry(A), Entry(B, 2), Entry(C, 3)]; await r.Capture();
        r.Displays.Entries = [Entry(A), Entry(C, 3)]; r.Provider.Paths[A] = @"C:\b.jpg";
        await r.Tick(); await r.Tick(); await r.Tick();
        Assert.AreEqual(@"C:\a.jpg", r.Provider.Paths[A]); Assert.AreEqual(3, r.Store.Items.Length);
        r.Provider.Paths[B] = @"C:\wrong.jpg"; r.Displays.Entries = [Entry(C, 9), Entry(B, 8), Entry(A, 7)];
        await r.Tick(); await r.Tick(); var confirmed = await r.Tick();
        Assert.AreEqual(@"C:\b.jpg", r.Provider.Paths[B]); Assert.AreEqual(@"C:\c.jpg", r.Provider.Paths[C]);
        Assert.AreEqual(2, r.Provider.Writes); Assert.AreEqual(3, confirmed.Displays.Count);
        Assert.IsNotNull(r.Store.Items.Single(a => a.DisplayId == B).LastRestored);
    }

    [TestMethod]
    public async Task Enumeration_order_alone_is_not_a_topology_change_or_assignment_key()
    {
        var r = new Rig(); await r.Capture(); r.Displays.Entries = [Entry(A, 99)]; r.Provider.Paths[A] = @"C:\manual.jpg";
        await r.Tick(); await r.Tick(); await r.Tick(); Assert.AreEqual(@"C:\manual.jpg", r.Store.Items[0].Path);
    }

    [TestMethod]
    public async Task Changed_topology_ids_protect_saved_wallpaper_and_revalidate_after_settling()
    {
        var r = new Rig(); await r.Capture();
        r.Displays.Entries = [Entry(A) with { ConnectionEvidence = new(DisplayConnection.DisplayPort, "new-path", "new-adapter", "new-luid", "DISPLAY42", 23, 99, 1) }];
        r.Provider.Paths[A] = @"C:\wrong.jpg"; await r.Tick(); await r.Tick(); await r.Tick();
        Assert.AreEqual(@"C:\a.jpg", r.Provider.Paths[A]); Assert.AreEqual(1, r.Provider.Writes);
    }

    [TestMethod]
    public async Task Resume_transient_mapping_is_retried_then_persisted_mismatch_is_restored()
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
        await r.Tick(1);

        Assert.AreEqual(@"C:\a.jpg", r.Provider.Paths[A]);
        Assert.AreEqual(1, r.Provider.Writes);
        Assert.AreEqual(@"C:\a.jpg", r.Store.Items.Single().Path,
            "The transient Windows wallpaper must never replace persisted intent.");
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
    public async Task Transient_mapping_race_does_not_consume_restore_attempt_or_block_later_recovery()
    {
        var r = new Rig();
        await r.Capture();
        r.Engine = new(r.Displays, r.Provider, r.Store, r.Time, r.Decisions);
        r.Provider.Paths[A] = @"C:\wrong.jpg";
        r.Provider.TransientWriteFailures = 1;

        var first = await r.Tick();
        var recovered = await r.Tick();

        Assert.AreEqual(WallpaperRestoreState.Pending, first.Displays[0].Wallpaper!.RestoreState);
        Assert.AreEqual(WallpaperRestoreState.Pending, recovered.Displays[0].Wallpaper!.RestoreState);
        Assert.AreEqual(@"C:\a.jpg", r.Provider.Paths[A]);
        Assert.AreEqual(2, r.Provider.Writes);
    }

    [TestMethod]
    public async Task First_confident_mapping_restores_before_topology_is_settled()
    {
        var r = new Rig(); await r.Capture();
        r.Engine = new(r.Displays, r.Provider, r.Store, r.Time, r.Decisions);
        r.Provider.Paths[A] = @"C:\wrong.jpg";
        r.Provider.Unmapped = true;

        await r.Tick(0);
        Assert.AreEqual(0, r.Provider.Writes);
        r.Provider.Unmapped = false;
        var fastPass = await r.Tick(1);

        Assert.AreEqual(1, r.Provider.Writes);
        Assert.AreEqual(@"C:\a.jpg", r.Provider.Paths[A]);
        Assert.AreEqual(WallpaperRestoreState.Pending, fastPass.Displays[0].Wallpaper!.RestoreState);
        Assert.IsTrue(r.Decisions.Items.Any(item => item.Action == "SetWallpaper call"
            && item.Reason.Contains("first-pass restore", StringComparison.Ordinal)));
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
    public async Task Missing_file_is_retained_without_attempts_or_silent_replacement()
    {
        var r = new Rig(); await r.Capture(); r.Provider.Missing.Add(@"C:\a.jpg"); r.Provider.Paths[A] = @"C:\other.jpg";
        for (var i = 0; i < 5; i++) Assert.AreEqual(WallpaperRestoreState.Blocked, (await r.Tick()).Displays[0].Wallpaper!.RestoreState);
        Assert.AreEqual(0, r.Provider.Writes); Assert.AreEqual(@"C:\a.jpg", r.Store.Items[0].Path);
    }

    [TestMethod]
    public async Task Query_failure_keeps_discovery_and_recovery_protects_existing_intent()
    {
        var r = new Rig(); await r.Capture(); r.Provider.QueryFails = true;
        var failed = await r.Tick(); Assert.AreEqual(1, failed.Displays.Count); Assert.IsTrue(failed.Warnings.Any());
        r.Provider.QueryFails = false; r.Provider.Paths[A] = @"C:\wrong.jpg";
        await r.Capture(); Assert.AreEqual(@"C:\a.jpg", r.Provider.Paths[A]);
    }

    [TestMethod]
    public async Task Failed_apply_attempt_is_not_retried_in_a_loop_or_captured_as_user_intent()
    {
        var r = new Rig(); await r.Capture(); r.Engine = new(r.Displays, r.Provider, r.Store, r.Time);
        r.Provider.Paths[A] = @"C:\wrong.jpg"; r.Provider.WriteFails = true; await r.Capture();
        for (var i = 0; i < 8; i++) await r.Tick();
        Assert.AreEqual(1, r.Provider.Writes); Assert.AreEqual(@"C:\a.jpg", r.Store.Items[0].Path);
    }

    [TestMethod]
    public async Task Delayed_confirmation_keeps_desired_path_and_writes_only_once()
    {
        var r = new Rig(); await r.Capture(); r.Engine = new(r.Displays, r.Provider, r.Store, r.Time);
        r.Provider.Paths[A] = @"C:\wrong.jpg"; r.Provider.DelayApply = true; await r.Capture();
        for (var i = 0; i < 5; i++) await r.Tick();
        Assert.AreEqual(1, r.Provider.Writes); Assert.AreEqual(@"C:\a.jpg", r.Store.Items[0].Path);
        r.Provider.Paths[A] = @"C:\a.jpg"; Assert.AreEqual(WallpaperRestoreState.Restored, (await r.Tick()).Displays[0].Wallpaper!.RestoreState);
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
    public async Task Late_common_wallpaper_after_restore_is_never_captured_and_converges_without_a_loop()
    {
        var r = new Rig();
        r.Displays.Entries = [Entry(A), Entry(B, 2), Entry(C, 3)];
        await r.Capture();
        var trusted = r.Store.Items.ToDictionary(item => item.DisplayId, item => item.Path);

        r.Displays.Entries = [Entry(A), Entry(C, 3)];
        await r.Tick();
        r.Provider.Paths[B] = @"C:\a.jpg";
        r.Provider.Paths[C] = @"C:\a.jpg";
        r.Displays.Entries = [Entry(A, 7), Entry(B, 8), Entry(C, 9)];
        await r.Tick();
        await r.Tick();
        await r.Tick();

        // A later Windows callback reports the same common image again.
        r.Provider.Paths[B] = @"C:\a.jpg";
        r.Provider.Paths[C] = @"C:\a.jpg";
        await r.Tick();
        await r.Tick();
        await r.Tick();

        CollectionAssert.AreEquivalent(trusted.Select(pair => $"{pair.Key}:{pair.Value}").ToArray(),
            r.Store.Items.Select(item => $"{item.DisplayId}:{item.Path}").ToArray());
        Assert.AreEqual(@"C:\b.jpg", r.Provider.Paths[B]);
        Assert.AreEqual(@"C:\c.jpg", r.Provider.Paths[C]);
        Assert.AreEqual(4, r.Provider.Writes,
            "Each actual B/C collapse requires one restore; confirmation callbacks must not write again.");
        Assert.IsFalse(r.Decisions.Items.Any(item => item.Action == "Capture" && item.CurrentPath == @"C:\a.jpg"
            && item.DisplayId is not null && item.DisplayId != A));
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
    public async Task Correlated_divergence_does_not_restart_an_unconfirmed_restore_epoch()
    {
        var r = new Rig();
        r.Displays.Entries = [Entry(A), Entry(B, 2), Entry(C, 3)];
        await r.Capture();
        r.Engine = new(r.Displays, r.Provider, r.Store, r.Time, r.Decisions);
        r.Provider.Paths[B] = @"C:\a.jpg";
        r.Provider.Paths[C] = @"C:\a.jpg";
        r.Provider.DelayApply = true;

        for (var i = 0; i < 10; i++) await r.Tick();

        Assert.AreEqual(2, r.Provider.Writes);
        Assert.AreEqual(@"C:\b.jpg", r.Store.Items.Single(item => item.DisplayId == B).Path);
        Assert.AreEqual(@"C:\c.jpg", r.Store.Items.Single(item => item.DisplayId == C).Path);
    }

    [TestMethod]
    public async Task Unsupported_global_mode_is_diagnostic_only()
    {
        var r = new Rig(); r.Provider.CanManage = false; await r.Capture();
        Assert.AreEqual(0, r.Store.Items.Length); Assert.AreEqual(0, r.Provider.Writes);
    }
}
