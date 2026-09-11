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

    private sealed class TemporarySettings : IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "DisplayCore.Tests", Guid.NewGuid().ToString("N"));

        public TemporarySettings() => Directory.CreateDirectory(_directory);
        public string Path => System.IO.Path.Combine(_directory, "settings.json");
        public void Dispose() => Directory.Delete(_directory, recursive: true);
    }
}
