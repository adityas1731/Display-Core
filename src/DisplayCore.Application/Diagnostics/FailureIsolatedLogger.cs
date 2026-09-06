using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DisplayCore.Application.Diagnostics;

/// <summary>Prevents diagnostic-provider failures from entering operational control flow.</summary>
public static class FailureIsolatedLogger
{
    public static ILogger<T> Wrap<T>(ILogger<T>? logger) => logger switch
    {
        null => NullLogger<T>.Instance,
        FailureIsolatedLoggerAdapter<T> isolated => isolated,
        _ => new FailureIsolatedLoggerAdapter<T>(logger)
    };

    internal static ILogger Wrap(ILogger? logger) => logger switch
    {
        null => NullLogger.Instance,
        FailureIsolatedLoggerAdapter isolated => isolated,
        _ => new FailureIsolatedLoggerAdapter(logger)
    };
}

public sealed class FailureIsolatedLoggerFactory(ILoggerFactory inner) : ILoggerFactory
{
    public ILogger CreateLogger(string categoryName)
    {
        try { return FailureIsolatedLogger.Wrap(inner.CreateLogger(categoryName)); }
        catch { return NullLogger.Instance; }
    }

    public void AddProvider(ILoggerProvider provider)
    {
        try { inner.AddProvider(provider); }
        catch { }
    }

    public void Dispose()
    {
        try { inner.Dispose(); }
        catch { }
    }
}

internal class FailureIsolatedLoggerAdapter(ILogger inner) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
    {
        try { return FailureIsolatedScope.Wrap(inner.BeginScope(state)); }
        catch { return null; }
    }

    public bool IsEnabled(LogLevel logLevel)
    {
        try { return inner.IsEnabled(logLevel); }
        catch { return false; }
    }

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        try { inner.Log(logLevel, eventId, state, exception, formatter); }
        catch { }
    }

    private sealed class FailureIsolatedScope(IDisposable inner) : IDisposable
    {
        public static IDisposable? Wrap(IDisposable? scope) => scope is null ? null : new FailureIsolatedScope(scope);

        public void Dispose()
        {
            try { inner.Dispose(); }
            catch { }
        }
    }
}

internal sealed class FailureIsolatedLoggerAdapter<T>(ILogger<T> inner)
    : FailureIsolatedLoggerAdapter(inner), ILogger<T>
{
}
