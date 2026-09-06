using DisplayCore.Platform.Windows.Startup;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class StartupRegistrationTests
{
    [TestMethod]
    public void Startup_command_quotes_full_executable_path_and_uses_background_switch()
    {
        var command = WindowsStartupRegistration.BuildCommand(@"C:\Program Files\DisplayCore\DisplayCore.App.exe");

        Assert.AreEqual(@"""C:\Program Files\DisplayCore\DisplayCore.App.exe"" --background", command);
    }

    [TestMethod]
    public void Enabled_requires_the_exact_expected_command()
    {
        var registry = new Registry();
        var startup = new WindowsStartupRegistration(registry, @"C:\Apps\DisplayCore.App.exe");
        registry.Value = @"""C:\Other\DisplayCore.App.exe"" --background";
        Assert.IsFalse(startup.IsEnabled());

        registry.Value = @"""C:\Apps\DisplayCore.App.exe"" --background";
        Assert.IsTrue(startup.IsEnabled());
    }

    [TestMethod]
    public void Enable_overwrites_one_named_value_and_disable_removes_it()
    {
        var registry = new Registry { Value = "stale" };
        var startup = new WindowsStartupRegistration(registry, @"C:\Apps\DisplayCore.App.exe");

        startup.SetEnabled(true);
        Assert.AreEqual("DisplayCore", registry.LastName);
        Assert.AreEqual(@"""C:\Apps\DisplayCore.App.exe"" --background", registry.Value);
        Assert.AreEqual(1, registry.Writes);

        startup.SetEnabled(false);
        Assert.AreEqual("DisplayCore", registry.LastName);
        Assert.IsNull(registry.Value);
        Assert.AreEqual(1, registry.Deletes);
    }

    private sealed class Registry : IUserRunRegistry
    {
        public string? Value;
        public string? LastName;
        public int Writes, Deletes;
        public string? Read(string name) { LastName = name; return Value; }
        public void Write(string name, string value) { LastName = name; Value = value; Writes++; }
        public void Delete(string name) { LastName = name; Value = null; Deletes++; }
    }
}
