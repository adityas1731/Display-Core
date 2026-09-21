using DisplayCore.Application.Startup;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class StartupLaunchDecisionTests
{
    [TestMethod]
    public void Process_command_line_recovers_startup_intent_when_activation_arguments_are_empty()
    {
        var startup = StartupLaunchDecision.IsWindowsStartup(
            activationArguments: string.Empty,
            processArguments: [@"C:\Apps\DisplayCore.exe", "--startup"]);

        Assert.IsTrue(startup);
    }

    [TestMethod]
    public void Legacy_background_argument_remains_compatible()
    {
        Assert.IsTrue(StartupLaunchDecision.IsWindowsStartup("--background"));
    }

    [TestMethod]
    public void Manual_launch_does_not_become_startup_launch()
    {
        Assert.IsFalse(StartupLaunchDecision.IsWindowsStartup(
            activationArguments: string.Empty,
            processArguments: [@"C:\Apps\DisplayCore.exe"]));
    }

    [DataTestMethod]
    [DataRow(true, true, true, true)]
    [DataRow(true, false, true, false)]
    [DataRow(false, true, true, false)]
    [DataRow(false, false, true, false)]
    [DataRow(true, true, false, false)]
    public void Background_decision_requires_startup_intent_preference_and_tray(
        bool startup, bool startMinimized, bool trayAvailable, bool expected)
    {
        Assert.AreEqual(expected,
            StartupLaunchDecision.ShouldStartInBackground(startup, startMinimized, trayAvailable));
    }
}
