using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Startup;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace DisplayCore.Platform.Windows.Startup;

internal interface IUserRunRegistry
{
    string? Read(string name);
    void Write(string name, string value);
    void Delete(string name);
}

public sealed class WindowsStartupRegistration : IStartupRegistration
{
    private const string ValueName = "DisplayCore";
    private readonly IUserRunRegistry _registry;
    private readonly string _executablePath;
    private readonly ILogger<WindowsStartupRegistration> _logger;

    public WindowsStartupRegistration(ILogger<WindowsStartupRegistration>? logger = null)
        : this(new UserRunRegistry(), Environment.ProcessPath
            ?? throw new StartupRegistrationException("The current executable path is unavailable."), logger) { }

    internal WindowsStartupRegistration(IUserRunRegistry registry, string executablePath,
        ILogger<WindowsStartupRegistration>? logger = null)
    {
        _registry = registry;
        _executablePath = Path.GetFullPath(executablePath);
        _logger = FailureIsolatedLogger.Wrap(logger);
    }

    public bool IsEnabled(bool startMinimized)
    {
        try
        {
            var registered = _registry.Read(ValueName);
            return string.Equals(registered, BuildCommand(_executablePath), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(registered, BuildLegacyCommand(_executablePath, startMinimized),
                    StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception)
        {
            throw new StartupRegistrationException("Could not read the per-user startup registration.", exception);
        }
    }

    public void SetEnabled(bool enabled, bool startMinimized)
    {
        try
        {
            if (enabled) _registry.Write(ValueName, BuildCommand(_executablePath));
            else _registry.Delete(ValueName);
            _logger.LogInformation("Per-user startup registration {StartupState}.", enabled ? "enabled" : "disabled");
        }
        catch (Exception exception)
        {
            throw new StartupRegistrationException("Could not update the per-user startup registration.", exception);
        }
    }

    internal static string BuildCommand(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        if (executablePath.Contains('"')) throw new ArgumentException("Executable path cannot contain a quote.", nameof(executablePath));
        return $"\"{Path.GetFullPath(executablePath)}\" {StartupLaunchDecision.WindowsStartupArgument}";
    }

    private static string BuildLegacyCommand(string executablePath, bool startMinimized)
    {
        var command = $"\"{Path.GetFullPath(executablePath)}\"";
        return startMinimized ? command + " " + StartupLaunchDecision.LegacyBackgroundArgument : command;
    }

    private sealed class UserRunRegistry : IUserRunRegistry
    {
        private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public string? Read(string name)
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: false);
            return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }

        public void Write(string name, string value)
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true)
                ?? throw new UnauthorizedAccessException("The per-user Run key could not be opened.");
            key.SetValue(name, value, RegistryValueKind.String);
        }

        public void Delete(string name)
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
            key?.DeleteValue(name, throwOnMissingValue: false);
        }
    }
}
