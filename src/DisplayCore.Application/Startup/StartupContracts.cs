namespace DisplayCore.Application.Startup;

public interface IStartupRegistration
{
    bool IsEnabled();
    void SetEnabled(bool enabled);
}

public sealed class StartupRegistrationException(string message, Exception? innerException = null)
    : Exception(message, innerException);
