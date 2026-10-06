using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;
using DisplayCore.Platform.Windows.Displays;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class WindowsDisplayBrightnessTests
{
    [TestMethod]
    public async Task Unavailable_Wmi_runtime_does_not_hide_the_laptop_settings()
    {
        var id = DisplayIdentity.Create();
        var provider = new Provider(id);
        var backend = new FakeBackend
        {
            ProbeFailure = new PlatformNotSupportedException("Windows WMI runtime unavailable.")
        };
        var brightness = new WindowsDisplayBrightnessService(provider, backend);
        var settings = new DisplaySettingsService(provider, new ModeCatalog(), new AdvancedInfo(),
            brightness: brightness);

        var snapshot = await settings.GetAsync(id);

        Assert.AreEqual(id, snapshot.DisplayId);
        Assert.AreEqual(new DisplayResolution(1920, 1080), snapshot.Resolution);
        Assert.AreEqual(new RefreshRate(60, 1), snapshot.RefreshRate);
        Assert.AreEqual("Integrated GPU", snapshot.Advanced.AdapterName);
        Assert.AreEqual(BrightnessCapabilityState.Unsupported, snapshot.Brightness!.State);
        Assert.IsFalse(snapshot.Brightness.CanWrite);
        Assert.AreEqual(0, backend.Writes.Count);

        backend.ProbeFailure = null;
        Assert.IsTrue((await brightness.GetAsync(id)).CanWrite);
        Assert.AreEqual(0, backend.Writes.Count);
    }

    [TestMethod] public void Ddc_range_is_normalized_to_percent()
        => Assert.AreEqual((uint)50, WindowsDisplayBrightnessService.Percent(50, 10, 90));

    [TestMethod] public void Percent_is_mapped_to_actual_ddc_range()
        => Assert.AreEqual((uint)50, WindowsDisplayBrightnessService.Raw(50, 10, 90, []));

    [TestMethod]
    public void Integrated_request_snaps_to_reported_level()
        => Assert.AreEqual((uint)40,
            WindowsDisplayBrightnessService.Raw(44, 0, 100, [0, 20, 40, 60, 80, 100]));

    [TestMethod]
    public async Task Internal_discovery_is_writable_without_mutating_hardware()
    {
        var id = DisplayIdentity.Create(); var backend = new FakeBackend();
        var service = new WindowsDisplayBrightnessService(new Provider(id), backend);

        var result = await service.GetAsync(id);

        Assert.IsTrue(result.CanWrite);
        Assert.AreEqual(0, backend.Writes.Count);
        Assert.AreEqual((uint)50, backend.Current);
    }

    [TestMethod]
    public async Task External_discovery_is_unsupported_and_never_touches_ddc()
    {
        var id = DisplayIdentity.Create(); var backend = new FakeBackend
            { Backend = BrightnessBackend.ExternalDdcCi };
        var service = new WindowsDisplayBrightnessService(
            new Provider(id, DisplayConnection.Hdmi), backend);

        var result = await service.GetAsync(id);

        Assert.IsFalse(result.CanWrite);
        Assert.AreEqual(BrightnessCapabilityState.Unsupported, result.State);
        Assert.AreEqual(0, backend.Probes);
        Assert.AreEqual(0, backend.Writes.Count);
        Assert.AreEqual((uint)50, backend.Current);
    }

    [TestMethod]
    public async Task External_write_is_rejected_without_touching_ddc()
    {
        var id = DisplayIdentity.Create(); var backend = new FakeBackend
            { Backend = BrightnessBackend.ExternalDdcCi };
        var service = new WindowsDisplayBrightnessService(
            new Provider(id, DisplayConnection.Hdmi), backend);
        var result = await service.SetAsync(id, 70);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(0, backend.Probes);
        Assert.AreEqual(0, backend.Writes.Count);
    }

    [TestMethod]
    public async Task Proven_write_is_reread_and_verified()
    {
        var id = DisplayIdentity.Create(); var backend = new FakeBackend();
        var service = new WindowsDisplayBrightnessService(new Provider(id), backend);
        await service.GetAsync(id);

        var result = await service.SetAsync(id, 70);

        Assert.IsTrue(result.Succeeded);
        Assert.IsTrue(result.Verified);
        Assert.AreEqual((uint)70, result.ObservedPercent);
    }

    [TestMethod]
    public async Task Verification_failure_attempts_and_verifies_restoration()
    {
        var id = DisplayIdentity.Create(); var backend = new FakeBackend();
        var service = new WindowsDisplayBrightnessService(new Provider(id), backend);
        await service.GetAsync(id);
        backend.MismatchNextWrite = true;

        var result = await service.SetAsync(id, 70);

        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.RestorationAttempted);
        Assert.IsTrue(result.RestorationVerified);
        Assert.AreEqual((uint)50, backend.Current);
    }

    private sealed class FakeBackend : IWindowsBrightnessBackend
    {
        public uint Current { get; private set; } = 50;
        public uint Maximum { get; init; } = 100;
        public int Probes { get; private set; }
        public BrightnessBackend Backend { get; init; } = BrightnessBackend.IntegratedWmi;
        public bool MismatchNextWrite { get; set; }
        public Exception? ProbeFailure { get; set; }
        public List<uint> Writes { get; } = [];
        public NativeBrightnessProbe? Probe(DisplayConnectionEvidence? connection)
        {
            Probes++;
            if (ProbeFailure is { } failure) throw failure;
            return new(Backend, 0, Current, Maximum, Backend == BrightnessBackend.IntegratedWmi
                ? Enumerable.Range(0, 101).Select(value => (byte)value).ToArray() : [], "route");
        }
        public NativeBrightnessWrite Set(DisplayConnectionEvidence? connection,
            string expectedRoute, uint rawValue)
        {
            Writes.Add(rawValue);
            if (MismatchNextWrite) { MismatchNextWrite = false; return new(true, Current); }
            Current = rawValue; return new(true, Current);
        }
    }

    private sealed class ModeCatalog : IDisplayModeCatalog
    {
        public Task<DisplayModeCatalogResult> GetModesAsync(DisplayIdentity displayId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DisplayModeCatalogResult([new(new(1920, 1080), new(60, 1))]));
    }

    private sealed class AdvancedInfo : IDisplayAdvancedInfoProvider
    {
        public Task<DisplayAdvancedInfo> GetInfoAsync(DisplayIdentity displayId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DisplayAdvancedInfo(AdapterName: "Integrated GPU"));
    }

    private sealed class Provider(DisplayIdentity id,
        DisplayConnection connection = DisplayConnection.Internal) : IDisplayProvider
    {
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
        {
            var display = new DetectedDisplay(1, "Display", "device", true, true,
                new(1920, 1080), new(60, 1), new(0, 0), DisplayOrientation.Landscape,
                connection, "ABC", "123");
            var identity = new DisplayIdentityResolution(id, IdentityResult.Matched,
                IdentityConfidence.Exact, "test", []);
            return Task.FromResult(new DisplaySnapshot(DateTimeOffset.UtcNow,
                [new DisplayEntry(display, []) { Identity = identity,
                    ConnectionEvidence = new(connection, "device", null,
                        "adapter", @"\\.\DISPLAY1", 0, 0, 0) }], []));
        }
    }
}
