using DisplayCore.Application.Appearance;
using DisplayCore.Platform.Windows.Persistence;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class AppearanceSettingsTests
{
    [DataTestMethod]
    [DataRow(AppearancePreference.System)]
    [DataRow(AppearancePreference.Light)]
    [DataRow(AppearancePreference.Dark)]
    public async Task Shared_preference_source_roundtrips_all_shell_and_settings_choices(AppearancePreference preference)
    {
        using var fixture = new TemporarySettings();
        var shared = new AppearanceSettings(new JsonAppearancePreferenceStore(fixture.Path));
        await shared.SetAsync(preference);
        Assert.AreEqual(preference, AppearancePresentation.FromIndex(AppearancePresentation.ToIndex(shared.Current)));
        var restarted = new AppearanceSettings(new JsonAppearancePreferenceStore(fixture.Path));
        Assert.AreEqual(preference, await restarted.LoadAsync());
    }
    [TestMethod]
    public async Task Preference_round_trips_through_local_json_settings()
    {
        using var fixture = new TemporarySettings();
        var first = new AppearanceSettings(new JsonAppearancePreferenceStore(fixture.Path));
        await first.SetAsync(AppearancePreference.Dark);

        var restarted = new AppearanceSettings(new JsonAppearancePreferenceStore(fixture.Path));

        Assert.AreEqual(AppearancePreference.Dark, await restarted.LoadAsync());
        StringAssert.Contains(await File.ReadAllTextAsync(fixture.Path), "\"Appearance\": \"Dark\"");
    }

    [TestMethod]
    public async Task Invalid_persisted_preference_falls_back_to_system()
    {
        using var fixture = new TemporarySettings();
        await File.WriteAllTextAsync(fixture.Path,
            """{"SchemaVersion":1,"Appearance":"Ultraviolet"}""");

        var settings = new AppearanceSettings(new JsonAppearancePreferenceStore(fixture.Path));

        Assert.AreEqual(AppearancePreference.System, await settings.LoadAsync());
    }

    [TestMethod]
    public async Task Missing_preference_defaults_to_system()
    {
        using var fixture = new TemporarySettings();
        var settings = new AppearanceSettings(new JsonAppearancePreferenceStore(fixture.Path));

        Assert.AreEqual(AppearancePreference.System, await settings.LoadAsync());
    }

    [TestMethod]
    public void System_light_dark_map_to_stable_settings_positions()
    {
        CollectionAssert.AreEqual(new[] { "System", "Light", "Dark" },
            AppearancePresentation.Options.Select(option => option.Label).ToArray());
        Assert.AreEqual(0, AppearancePresentation.ToIndex(AppearancePreference.System));
        Assert.AreEqual(1, AppearancePresentation.ToIndex(AppearancePreference.Light));
        Assert.AreEqual(2, AppearancePresentation.ToIndex(AppearancePreference.Dark));
        Assert.AreEqual(AppearancePreference.System, AppearancePresentation.FromIndex(-1));
        Assert.AreEqual(AppearancePreference.Light, AppearancePresentation.FromIndex(1));
        Assert.AreEqual(AppearancePreference.Dark, AppearancePresentation.FromIndex(2));
    }

    [TestMethod]
    public void Reference_toggle_geometry_and_normal_colors_are_exact()
    {
        Assert.AreEqual(48d, ThemeTogglePresentation.TrackWidth);
        Assert.AreEqual(28d, ThemeTogglePresentation.TrackHeight);
        Assert.AreEqual(14d, ThemeTogglePresentation.TrackRadius);
        Assert.AreEqual(20d, ThemeTogglePresentation.DiskSize);
        Assert.AreEqual(4d, ThemeTogglePresentation.DiskY);
        Assert.AreEqual(4d, ThemeTogglePresentation.DarkDiskX);
        Assert.AreEqual(24d, ThemeTogglePresentation.LightDiskX);
        Assert.AreEqual(20d, ThemeTogglePresentation.DiskTravel);
        Assert.AreEqual(2d, ThemeTogglePresentation.MaskRight);
        Assert.AreEqual(32d, ThemeTogglePresentation.MaskDarkSize);
        Assert.AreEqual(1d, ThemeTogglePresentation.MaskLightSize);
        Assert.AreEqual(14d, ThemeTogglePresentation.MaskDarkX);
        Assert.AreEqual(45d, ThemeTogglePresentation.MaskLightX);
        Assert.AreEqual(46d, ThemeTogglePresentation.MaskRightEdge);

        var light = ThemeTogglePresentation.State(light: true);
        Assert.AreEqual(24d, light.DiskX);
        Assert.AreEqual(1d, light.MaskWidth);
        Assert.AreEqual(1d, light.MaskHeight);
        Assert.AreEqual(14d, light.MaskY);
        Assert.AreEqual(.5d, light.MaskRadius);
        Assert.AreEqual(0xff404346u, light.TrackColor);
        Assert.AreEqual(0xffdce0e3u, light.DiskColor);

        var dark = ThemeTogglePresentation.State(light: false);
        Assert.AreEqual(4d, dark.DiskX);
        Assert.AreEqual(32d, dark.MaskWidth);
        Assert.AreEqual(32d, dark.MaskHeight);
        Assert.AreEqual(-2d, dark.MaskY);
        Assert.AreEqual(16d, dark.MaskRadius);
        Assert.AreEqual(0xffdce0e3u, dark.TrackColor);
        Assert.AreEqual(0xff2d2f31u, dark.DiskColor);
    }

    [TestMethod]
    public void Reference_toggle_interaction_colors_and_timing_are_exact()
    {
        Assert.AreEqual(0xff2d2f31u, ThemeTogglePresentation.TrackColor(true, ThemeToggleInteraction.Hover));
        Assert.AreEqual(0xff141516u, ThemeTogglePresentation.TrackColor(true, ThemeToggleInteraction.Pressed));
        Assert.AreEqual(0xfffcfefeu, ThemeTogglePresentation.TrackColor(false, ThemeToggleInteraction.Hover));
        Assert.AreEqual(0xffcdd1d5u, ThemeTogglePresentation.TrackColor(false, ThemeToggleInteraction.Pressed));
        Assert.AreEqual(TimeSpan.FromMilliseconds(200), ThemeTogglePresentation.Duration);
        Assert.AreEqual(0d, ThemeTogglePresentation.EaseInOut(0), .000001);
        Assert.AreEqual(.5d, ThemeTogglePresentation.EaseInOut(.5), .000001);
        Assert.AreEqual(1d, ThemeTogglePresentation.EaseInOut(1), .000001);
        Assert.IsTrue(ThemeTogglePresentation.EaseInOut(.25) < .25);
        Assert.IsTrue(ThemeTogglePresentation.EaseInOut(.75) > .75);
    }

    [TestMethod]
    public void System_resolution_and_quick_toggle_keep_one_theme_source_of_truth()
    {
        Assert.IsTrue(AppearancePresentation.ResolveEffectiveLight(AppearancePreference.System, true));
        Assert.IsFalse(AppearancePresentation.ResolveEffectiveLight(AppearancePreference.System, false));
        Assert.IsTrue(AppearancePresentation.ResolveEffectiveLight(AppearancePreference.Light, false));
        Assert.IsFalse(AppearancePresentation.ResolveEffectiveLight(AppearancePreference.Dark, true));
        Assert.AreEqual(AppearancePreference.Light, AppearancePresentation.FromQuickToggle(true));
        Assert.AreEqual(AppearancePreference.Dark, AppearancePresentation.FromQuickToggle(false));
    }

    [TestMethod]
    public void Rapid_appearance_requests_accept_only_the_latest_version()
    {
        var requests = new LatestAppearanceRequest();
        var versions = Enumerable.Range(0, 10).Select(_ => requests.Begin()).ToArray();

        CollectionAssert.AreEqual(new[] { false, false, false, false, false, false, false, false, false, true },
            versions.Select(requests.IsCurrent).ToArray());
    }

    private sealed class TemporarySettings : IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "DisplayCore.Tests", Guid.NewGuid().ToString("N"));

        public TemporarySettings() => Directory.CreateDirectory(_directory);
        public string Path => System.IO.Path.Combine(_directory, "settings.json");
        public void Dispose() => Directory.Delete(_directory, recursive: true);
    }
}
