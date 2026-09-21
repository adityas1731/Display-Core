using DisplayCore.Application.Background;
using DisplayCore.Platform.Windows.Persistence;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class StartMinimizedPreferenceTests
{
    [TestMethod]
    public async Task Missing_preference_preserves_existing_minimized_startup_behavior()
    {
        var preference = new StartMinimizedPreference(new MemoryStore());

        await preference.LoadAsync();

        Assert.IsTrue(preference.Enabled);
    }

    [TestMethod]
    public async Task Json_preference_roundtrips_foreground_startup_choice()
    {
        var directory = Path.Combine(Path.GetTempPath(), "DisplayCore.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "startup.json");
        try
        {
            var writer = new JsonStartMinimizedPreferenceStore(path);
            await writer.SaveAsync(false);

            var reader = new JsonStartMinimizedPreferenceStore(path);
            Assert.AreEqual(false, await reader.LoadAsync());
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class MemoryStore : IStartMinimizedPreferenceStore
    {
        public Task<bool?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult<bool?>(null);
        public Task SaveAsync(bool enabled, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
