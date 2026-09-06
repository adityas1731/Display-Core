using DisplayCore.Application.Profiles;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Profiles;
using DisplayCore.Platform.Windows.Persistence;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class DisplayProfileStoreTests
{
    private string _directory = null!;
    private string PathName => Path.Combine(_directory, "profiles.json");
    [TestInitialize] public void Initialize() => _directory = Directory.CreateTempSubdirectory("DisplayCore-profile-tests-").FullName;
    [TestCleanup] public void Cleanup() => Directory.Delete(_directory, recursive: true);

    [TestMethod]
    public async Task Save_load_atomic_overwrite_and_backup_preserve_profile()
    {
        var profile = Profile();
        await using (var session = await new JsonDisplayProfileStore(PathName).OpenAsync()) await session.SaveAsync([profile]);
        await using (var session = await new JsonDisplayProfileStore(PathName).OpenAsync())
        {
            AssertProfile(profile, session.Profiles.Single());
            await session.SaveAsync([profile with { Name = "Updated", UpdatedAt = profile.UpdatedAt.AddMinutes(1) }]);
        }
        await using var backup = await new JsonDisplayProfileStore(PathName + ".bak").OpenAsync();
        AssertProfile(profile, backup.Profiles.Single());
        Assert.AreEqual(0, Directory.GetFiles(_directory, "*.tmp").Length);
    }

    [DataTestMethod]
    [DataRow("broken")]
    [DataRow("{\"SchemaVersion\":99,\"Profiles\":[]}")]
    [DataRow("{\"SchemaVersion\":1,\"Profiles\":null}")]
    public async Task Corrupt_or_future_store_is_preserved(string contents)
    {
        await File.WriteAllTextAsync(PathName, contents);
        await Assert.ThrowsExceptionAsync<DisplayProfileException>(async () =>
        {
            await using var ignored = await new JsonDisplayProfileStore(PathName).OpenAsync();
        });
        Assert.AreEqual(contents, await File.ReadAllTextAsync(PathName));
    }

    private static DisplayProfile Profile()
    {
        var now = DateTimeOffset.UtcNow;
        return new(Guid.NewGuid(), "All", [new(DisplayIdentity.Create(), true, true, new(0, 0),
            new(1920, 1080), new(60, 1), DisplayOrientation.Landscape)], now, now);
    }

    private static void AssertProfile(DisplayProfile expected, DisplayProfile actual)
    {
        Assert.AreEqual(expected.Id, actual.Id);
        Assert.AreEqual(expected.Name, actual.Name);
        Assert.AreEqual(expected.CreatedAt, actual.CreatedAt);
        Assert.AreEqual(expected.UpdatedAt, actual.UpdatedAt);
        CollectionAssert.AreEqual(expected.Displays.ToArray(), actual.Displays.ToArray());
    }
}
