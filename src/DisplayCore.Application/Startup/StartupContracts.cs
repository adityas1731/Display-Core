namespace DisplayCore.Application.Startup;

public interface IStartupRegistration
{
    bool IsEnabled(bool startMinimized);
    void SetEnabled(bool enabled, bool startMinimized);
}

public sealed class StartupRegistrationException(string message, Exception? innerException = null)
    : Exception(message, innerException);
