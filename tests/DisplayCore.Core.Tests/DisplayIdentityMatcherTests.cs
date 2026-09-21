using DisplayCore.Core.Displays;

namespace DisplayCore.Core.Tests;

[TestClass]
public sealed class DisplayIdentityMatcherTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-09-05T12:00:00Z");
    private readonly DisplayIdentityMatcher _matcher = new();

    private static DisplayObservation Observe(string? serial = "ABC123", string? instance = "device-a", string? name = "Endpoint")
        => new(new(1, name ?? "", "path-a", true, true, new(1920, 1080), new(60, 1), new(0, 0),
            DisplayOrientation.Landscape, DisplayConnection.Hdmi, "ABC", "1234"),
            new() { Manufacturer = "ABC", Product = "1234", SerialNumber = serial, DeviceInstanceId = instance },
            new(DisplayConnection.Hdmi, "path-a", "adapter-path", "luid", "DISPLAY1", 1, 2, 3));
    private static DisplayObservation InternalPanel(string instance = "panel-device", string container = "machine-container",
        string edidHash = "EDID-HASH", bool correlated = true) => new(
        new(7, "Internal panel", "panel-path", true, true, new(2560, 1600), new(60, 1), new(0, 0),
            DisplayOrientation.Landscape, DisplayConnection.Internal, "LEN", "40A6"),
        new()
        {
            Manufacturer = "LEN", Product = "40A6", DeviceInstanceId = instance, ContainerId = container,
            EdidHash = edidHash, HardwareIds = ["MONITOR\\LEN40A6"], IsInternal = true,
            MonitorPathCorrelated = correlated
        },
        new(DisplayConnection.Internal, "panel-path", "adapter-path", "luid", "DISPLAY1", 0, 0, 0));
    private DisplayReconciliation First(params DisplayObservation[] observations) => _matcher.Reconcile(observations, [], Now);

    [TestMethod]
    public void New_endpoint_gets_owned_guid_and_repeat_preserves_it()
    {
        var observation = Observe();
        var first = First(observation);
        Assert.AreEqual(IdentityResult.New, first.Resolutions[0].Result);
        Assert.AreNotEqual(Guid.Empty, first.Resolutions[0].Id!.Value.Value);
        var repeated = _matcher.Reconcile([observation], first.KnownDisplays, Now.AddMinutes(1));
        Assert.AreEqual(first.Resolutions[0].Id, repeated.Resolutions[0].Id);
        Assert.AreEqual(IdentityConfidence.Exact, repeated.Resolutions[0].Confidence);
        Assert.AreEqual(Now, repeated.KnownDisplays[0].FirstSeen);
        Assert.AreEqual(Now.AddMinutes(1), repeated.KnownDisplays[0].LastSeen);
    }

    [DataTestMethod]
    [DataRow("enumeration")]
    [DataRow("source-target")]
    [DataRow("position")]
    [DataRow("windows-number")]
    [DataRow("adapter")]
    [DataRow("connection")]
    [DataRow("resolution-name")]
    public void Topology_and_route_changes_do_not_change_serial_identity(string change)
    {
        var original = Observe();
        var current = change switch
        {
            "enumeration" => original with { Display = original.Display with { EnumerationId = 99 } },
            "source-target" => original with { Connection = original.Connection! with { SourceId = 123, TargetId = 987 } },
            "position" => original with { Display = original.Display with { Position = new(-1920, 700) } },
            "windows-number" => original with { Connection = original.Connection! with { SourceName = "DISPLAY9" } },
            "adapter" => original with { Connection = original.Connection! with { AdapterId = "different-luid", AdapterDevicePath = "different-adapter" } },
            "connection" => original with
            {
                Evidence = original.Evidence with { DeviceInstanceId = "different-instance", ContainerId = "different-container" },
                Connection = original.Connection! with { Connection = DisplayConnection.IndirectWired, MonitorDevicePath = "dock-path" }
            },
            _ => original with { Display = original.Display with { Resolution = new(3840, 2160), Name = "Renamed" } }
        };
        var first = First(original);
        var next = _matcher.Reconcile([current], first.KnownDisplays, Now);
        Assert.AreEqual(first.Resolutions[0].Id, next.Resolutions[0].Id);
        Assert.AreEqual(IdentityConfidence.Exact, next.Resolutions[0].Confidence);
    }

    [DataTestMethod]
    [DataRow(DisplayConnection.Hdmi, "HDMI TV")]
    [DataRow(DisplayConnection.Internal, "Laptop panel")]
    [DataRow(DisplayConnection.IndirectWired, "Dock display")]
    [DataRow(DisplayConnection.IndirectVirtual, "Virtual endpoint")]
    [DataRow(DisplayConnection.DisplayPort, "Projector")]
    [DataRow(DisplayConnection.Unknown, "")]
    public void Endpoint_types_and_missing_names_are_generic(DisplayConnection connection, string name)
    {
        var observation = Observe(name: name);
        observation = observation with { Display = observation.Display with { Connection = connection }, Evidence = observation.Evidence with { IsInternal = connection == DisplayConnection.Internal } };
        var first = First(observation);
        Assert.AreEqual(first.Resolutions[0].Id, _matcher.Reconcile([observation], first.KnownDisplays, Now).Resolutions[0].Id);
    }

    [TestMethod]
    public void Disappearance_retains_record_and_reconnect_preserves_id()
    {
        var first = First(Observe());
        var absent = _matcher.Reconcile([], first.KnownDisplays, Now.AddMinutes(1));
        Assert.AreEqual(1, absent.KnownDisplays.Count);
        Assert.AreEqual(Now, absent.KnownDisplays[0].LastSeen);
        Assert.AreEqual(first.Resolutions[0].Id, _matcher.Reconcile([Observe()], absent.KnownDisplays, Now.AddMinutes(2)).Resolutions[0].Id);
    }

    [TestMethod]
    public void Identical_models_with_unique_serials_match_even_after_order_and_connections_swap()
    {
        var a = Observe("SERIAL-A", "instance-a");
        var b = Observe("SERIAL-B", "instance-b");
        var first = First(a, b);
        var next = _matcher.Reconcile([b with { Evidence = b.Evidence with { DeviceInstanceId = "instance-a" } },
            a with { Evidence = a.Evidence with { DeviceInstanceId = "instance-b" } }], first.KnownDisplays, Now);
        Assert.AreEqual(first.Resolutions[1].Id, next.Resolutions[0].Id);
        Assert.AreEqual(first.Resolutions[0].Id, next.Resolutions[1].Id);
    }

    [TestMethod]
    public void Identical_models_without_distinguishing_evidence_are_ambiguous_on_first_sighting()
    {
        var result = First(Observe(null, null), Observe(null, null));
        Assert.AreEqual(0, result.KnownDisplays.Count);
        Assert.IsTrue(result.Resolutions.All(r => r.Id is null && r.Confidence == IdentityConfidence.Ambiguous));
    }

    [TestMethod]
    public void Serialless_distinct_instances_are_probable_and_lost_instances_are_ambiguous()
    {
        var a = Observe(null, "a");
        var b = Observe(null, "b");
        var first = First(a, b);
        var repeated = _matcher.Reconcile([b, a], first.KnownDisplays, Now);
        Assert.AreEqual(first.Resolutions[1].Id, repeated.Resolutions[0].Id);
        Assert.AreEqual(IdentityConfidence.Probable, repeated.Resolutions[0].Confidence);
        var moved = _matcher.Reconcile([Observe(null, "new-path")], first.KnownDisplays, Now);
        Assert.IsNull(moved.Resolutions[0].Id);
        Assert.AreEqual(2, moved.Resolutions[0].Candidates.Count);
    }

    [TestMethod]
    public void Missing_all_fields_creates_once_then_requires_more_evidence()
    {
        var observation = Observe(null, null) with { Evidence = new() };
        var first = First(observation);
        Assert.AreEqual(IdentityConfidence.Insufficient, first.Resolutions[0].Confidence);
        var next = _matcher.Reconcile([observation], first.KnownDisplays, Now);
        Assert.AreEqual(IdentityResult.Ambiguous, next.Resolutions[0].Result);
        Assert.AreEqual(1, next.KnownDisplays.Count);
    }

    [TestMethod]
    public void Missing_edid_can_use_instance_but_only_as_probable()
    {
        var observation = Observe() with { Evidence = new() { DeviceInstanceId = "opaque-device" } };
        var first = First(observation);
        var next = _matcher.Reconcile([observation], first.KnownDisplays, Now);
        Assert.AreEqual(first.Resolutions[0].Id, next.Resolutions[0].Id);
        Assert.AreEqual(IdentityConfidence.Probable, next.Resolutions[0].Confidence);
    }

    [TestMethod]
    public void Contradictory_serial_prevents_same_instance_or_container_match()
    {
        var first = First(Observe("SERIAL-A"));
        var next = _matcher.Reconcile([Observe("SERIAL-B")], first.KnownDisplays, Now);
        Assert.AreNotEqual(first.Resolutions[0].Id, next.Resolutions[0].Id);
        Assert.AreEqual(2, next.KnownDisplays.Count);
    }

    [TestMethod]
    public void Contradictory_manufacturer_or_product_blocks_match()
    {
        var original = Observe();
        var first = First(original);
        foreach (var evidence in new[] { original.Evidence with { Manufacturer = "XYZ" }, original.Evidence with { Product = "9999" } })
            Assert.AreNotEqual(first.Resolutions[0].Id, _matcher.Reconcile([original with { Evidence = evidence }], first.KnownDisplays, Now).Resolutions[0].Id);
    }

    [TestMethod]
    public void Duplicate_serials_cannot_claim_exact_and_shared_instances_cannot_claim_one_id_twice()
    {
        var original = Observe();
        var first = First(original);
        var next = _matcher.Reconcile([original, original], first.KnownDisplays, Now);
        Assert.IsTrue(next.Resolutions.All(r => r.Id is null));
        Assert.AreEqual(1, next.KnownDisplays.Count);
    }

    [TestMethod]
    public void Stronger_claim_wins_over_weak_claim_independent_of_order()
    {
        var first = First(Observe());
        var weak = Observe(null);
        foreach (var observations in new[] { new[] { Observe(), weak }, new[] { weak, Observe() } })
        {
            var next = _matcher.Reconcile(observations, first.KnownDisplays, Now);
            Assert.AreEqual(1, next.Resolutions.Count(r => r.Id.HasValue));
            Assert.AreEqual(IdentityConfidence.Exact, next.Resolutions.Single(r => r.Id.HasValue).Confidence);
        }
    }

    [TestMethod]
    public void Shared_internal_container_does_not_identify_a_panel()
    {
        var panel = Observe(null, "panel-a") with { Evidence = new() { Manufacturer = "ABC", Product = "1234", IsInternal = true, ContainerId = "machine", DeviceInstanceId = "panel-a" } };
        var first = First(panel);
        var replaced = panel with { Evidence = panel.Evidence with { DeviceInstanceId = "panel-b" } };
        Assert.IsNull(_matcher.Reconcile([replaced], first.KnownDisplays, Now).Resolutions[0].Id);
    }

    [TestMethod]
    public void Correlated_serialless_internal_panel_composite_is_strong_on_first_sighting_and_restart()
    {
        var panel = InternalPanel();

        var first = First(panel);
        var restarted = _matcher.Reconcile([panel], first.KnownDisplays, Now.AddMinutes(1));

        Assert.AreEqual(IdentityConfidence.Strong, first.Resolutions.Single().Confidence);
        Assert.AreEqual(first.Resolutions.Single().Id, restarted.Resolutions.Single().Id);
        Assert.AreEqual(IdentityResult.Matched, restarted.Resolutions.Single().Result);
        Assert.AreEqual(IdentityConfidence.Strong, restarted.Resolutions.Single().Confidence);
    }

    [TestMethod]
    public void Existing_probable_internal_panel_is_upgraded_only_after_correlated_composite_matches()
    {
        var current = InternalPanel();
        var id = DisplayIdentity.Create();
        var legacyEvidence = current.Evidence with { MonitorPathCorrelated = false };
        var known = new KnownDisplay(id, current.Display.Name, legacyEvidence, IdentityConfidence.Probable,
            Now.AddDays(-1), Now.AddDays(-1), current.Connection);

        var result = _matcher.Reconcile([current], [known], Now);

        Assert.AreEqual(id, result.Resolutions.Single().Id);
        Assert.AreEqual(IdentityConfidence.Strong, result.Resolutions.Single().Confidence);
        Assert.IsTrue(result.KnownDisplays.Single().Evidence.MonitorPathCorrelated);
    }

    [TestMethod]
    public void Internal_panel_composite_ignores_reenumerated_route_but_not_changed_hardware_evidence()
    {
        var panel = InternalPanel();
        var first = First(panel);
        var reenumerated = panel with
        {
            Display = panel.Display with { EnumerationId = 99, Position = new(-500, 300) },
            Connection = panel.Connection! with
            {
                MonitorDevicePath = "new-panel-path", AdapterId = "new-target-adapter",
                SourceName = "DISPLAY9", SourceId = 42, TargetId = 77
            }
        };
        var replacement = panel with { Evidence = panel.Evidence with { DeviceInstanceId = "replacement-device" } };

        Assert.AreEqual(first.Resolutions.Single().Id,
            _matcher.Reconcile([reenumerated], first.KnownDisplays, Now.AddMinutes(1)).Resolutions.Single().Id);
        Assert.AreNotEqual(first.Resolutions.Single().Id,
            _matcher.Reconcile([replacement], first.KnownDisplays, Now.AddMinutes(2)).Resolutions.Single().Id);
    }

    [TestMethod]
    public void Ambiguous_internal_candidates_remain_untrusted()
    {
        var panel = InternalPanel();

        var result = First(panel, panel);

        Assert.IsTrue(result.Resolutions.All(resolution => resolution is
            { Id: null, Result: IdentityResult.Ambiguous, Confidence: IdentityConfidence.Ambiguous }));
        Assert.AreEqual(0, result.KnownDisplays.Count);
    }

    [DataTestMethod]
    [DataRow("correlation")]
    [DataRow("edid")]
    [DataRow("instance")]
    [DataRow("container")]
    [DataRow("hardware")]
    public void Incomplete_internal_composite_is_not_trusted(string missing)
    {
        var panel = InternalPanel();
        panel = panel with
        {
            Evidence = missing switch
            {
                "correlation" => panel.Evidence with { MonitorPathCorrelated = false },
                "edid" => panel.Evidence with { EdidHash = null },
                "instance" => panel.Evidence with { DeviceInstanceId = null },
                "container" => panel.Evidence with { ContainerId = null },
                _ => panel.Evidence with { HardwareIds = [] }
            }
        };

        Assert.IsFalse(First(panel).Resolutions.Single().Confidence is IdentityConfidence.Strong or IdentityConfidence.Exact);
    }

    [TestMethod]
    public void Serialless_external_monitor_with_same_composite_remains_probable()
    {
        var panel = InternalPanel();
        var external = panel with
        {
            Display = panel.Display with { Connection = DisplayConnection.DisplayPort },
            Evidence = panel.Evidence with { IsInternal = false },
            Connection = panel.Connection! with { Connection = DisplayConnection.DisplayPort }
        };

        Assert.AreEqual(IdentityConfidence.Probable, First(external).Resolutions.Single().Confidence);
    }

    [TestMethod]
    public void Driver_unique_instance_is_strong_but_container_alone_is_probable()
    {
        var unique = Observe(null) with { Evidence = Observe(null).Evidence with { DeviceInstanceIsUnique = true } };
        var first = First(unique);
        Assert.AreEqual(IdentityConfidence.Strong, _matcher.Reconcile([unique], first.KnownDisplays, Now).Resolutions[0].Confidence);
        var container = Observe(null, null) with { Evidence = Observe(null, null).Evidence with { ContainerId = "container" } };
        first = First(container);
        Assert.AreEqual(IdentityConfidence.Probable, _matcher.Reconcile([container], first.KnownDisplays, Now).Resolutions[0].Confidence);
    }

    [DataTestMethod]
    [DataRow("00000000")]
    [DataRow("FFFFFFFF")]
    [DataRow("unknown")]
    [DataRow(" N/A ")]
    public void Placeholder_serials_are_not_identity_proof(string serial)
        => Assert.AreEqual(IdentityConfidence.Probable, First(Observe(serial)).Resolutions[0].Confidence);

    [TestMethod]
    public void Temporary_metadata_loss_does_not_erase_previous_serial()
    {
        var first = First(Observe());
        var weak = _matcher.Reconcile([Observe(null)], first.KnownDisplays, Now);
        Assert.AreEqual("ABC123", weak.KnownDisplays[0].Evidence.SerialNumber);
        var restored = _matcher.Reconcile([Observe(instance: "new-route")], weak.KnownDisplays, Now);
        Assert.AreEqual(first.Resolutions[0].Id, restored.Resolutions[0].Id);
    }

    [TestMethod]
    public void Same_device_instance_retains_previous_unique_capability_when_current_evidence_is_missing()
    {
        var original = Observe(null) with { Evidence = Observe(null).Evidence with { DeviceInstanceIsUnique = true } };
        var first = First(original);
        var degraded = original with { Evidence = original.Evidence with { DeviceInstanceIsUnique = false } };
        var next = _matcher.Reconcile([degraded], first.KnownDisplays, Now.AddMinutes(1));
        Assert.AreEqual(first.Resolutions[0].Id, next.Resolutions[0].Id);
        Assert.IsTrue(next.KnownDisplays[0].Evidence.DeviceInstanceIsUnique);
    }

    [TestMethod]
    public void Changed_device_instance_does_not_inherit_previous_unique_capability()
    {
        var original = Observe() with { Evidence = Observe().Evidence with { DeviceInstanceIsUnique = true } };
        var first = First(original);
        var moved = original with
        {
            Evidence = original.Evidence with { DeviceInstanceId = "replacement-instance", DeviceInstanceIsUnique = false }
        };
        var next = _matcher.Reconcile([moved], first.KnownDisplays, Now.AddMinutes(1));
        Assert.AreEqual(first.Resolutions[0].Id, next.Resolutions[0].Id);
        Assert.IsFalse(next.KnownDisplays[0].Evidence.DeviceInstanceIsUnique);
    }

    [TestMethod]
    public void Temporary_loss_of_internal_classification_does_not_erase_stored_evidence()
    {
        var original = Observe() with { Evidence = Observe().Evidence with { IsInternal = true } };
        var first = First(original);
        var degraded = original with { Evidence = original.Evidence with { IsInternal = false } };
        var next = _matcher.Reconcile([degraded], first.KnownDisplays, Now.AddMinutes(1));
        Assert.AreEqual(first.Resolutions[0].Id, next.Resolutions[0].Id);
        Assert.IsTrue(next.KnownDisplays[0].Evidence.IsInternal);
    }

    [TestMethod]
    public void Evidence_retention_does_not_bypass_contradiction_or_ambiguity_protections()
    {
        var original = Observe() with { Evidence = Observe().Evidence with { DeviceInstanceIsUnique = true, IsInternal = true } };
        var first = First(original);

        var contradiction = original with
        {
            Evidence = original.Evidence with { SerialNumber = "DIFFERENT", DeviceInstanceIsUnique = false, IsInternal = false }
        };
        var contradicted = _matcher.Reconcile([contradiction], first.KnownDisplays, Now.AddMinutes(1));
        Assert.AreNotEqual(first.Resolutions[0].Id, contradicted.Resolutions[0].Id);

        var duplicate = original with { Evidence = original.Evidence with { DeviceInstanceIsUnique = false, IsInternal = false } };
        var ambiguous = _matcher.Reconcile([duplicate, duplicate], first.KnownDisplays, Now.AddMinutes(1));
        Assert.IsTrue(ambiguous.Resolutions.All(r => r.Id is null && r.Result == IdentityResult.Ambiguous));
        Assert.IsTrue(first.KnownDisplays[0].Evidence.DeviceInstanceIsUnique);
        Assert.IsTrue(first.KnownDisplays[0].Evidence.IsInternal);
    }

    [TestMethod]
    public void First_sighting_of_duplicate_serials_uses_distinct_instances_only_as_probable()
    {
        var result = First(Observe(instance: "one"), Observe(instance: "two"));
        Assert.AreEqual(2, result.KnownDisplays.Count);
        Assert.IsTrue(result.Resolutions.All(r => r.Confidence == IdentityConfidence.Probable));
        var next = _matcher.Reconcile([Observe(instance: "two"), Observe(instance: "one")], result.KnownDisplays, Now);
        Assert.AreEqual(result.Resolutions[1].Id, next.Resolutions[0].Id);
        Assert.AreEqual(IdentityConfidence.Probable, next.Resolutions[0].Confidence);
    }

    [TestMethod]
    public void Case_whitespace_and_null_terminator_do_not_change_meaning()
    {
        var observation = Observe();
        var first = First(observation);
        var normalized = observation with { Evidence = observation.Evidence with { Manufacturer = " abc ", Product = "1234\0", SerialNumber = " abc123 " } };
        Assert.AreEqual(first.Resolutions[0].Id, _matcher.Reconcile([normalized], first.KnownDisplays, Now).Resolutions[0].Id);
        Assert.IsNull(DisplayIdentityEvidence.Normalize("\0"));
    }

    [TestMethod]
    public void Conflicting_numeric_serial_blocks_equal_text_serial_and_device_instance()
    {
        var observation = Observe() with { Evidence = Observe().Evidence with { NumericSerial = "00000123" } };
        var first = First(observation);
        var conflicting = observation with { Evidence = observation.Evidence with { NumericSerial = "00000456" } };
        Assert.AreNotEqual(first.Resolutions[0].Id, _matcher.Reconcile([conflicting], first.KnownDisplays, Now).Resolutions[0].Id);
    }
}
