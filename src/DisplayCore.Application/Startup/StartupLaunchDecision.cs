namespace DisplayCore.Application.Startup;

public static class StartupLaunchDecision
{
    public const string WindowsStartupArgument = "--startup";
    public const string LegacyBackgroundArgument = "--background";

    public static bool IsWindowsStartup(string? activationArguments,
        IReadOnlyList<string>? processArguments = null) =>
        ContainsStartupArgument(SplitActivationArguments(activationArguments)) ||
        ContainsStartupArgument(processArguments ?? []);

    public static bool ShouldStartInBackground(bool launchedForWindowsStartup, bool startMinimized,
        bool trayAvailable) => launchedForWindowsStartup && startMinimized && trayAvailable;

    private static IEnumerable<string> SplitActivationArguments(string? arguments) =>
        arguments?.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    private static bool ContainsStartupArgument(IEnumerable<string> arguments) => arguments.Any(argument =>
        string.Equals(argument.Trim('"'), WindowsStartupArgument, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(argument.Trim('"'), LegacyBackgroundArgument, StringComparison.OrdinalIgnoreCase));
}
