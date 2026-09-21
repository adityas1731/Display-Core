namespace DisplayCore.Application.Diagnostics;

public sealed record DiagnosticLoggingStatus(bool Enabled, string? Error = null)
{
    public bool Available => Error is null;
}

public interface IDiagnosticLoggingSettings
{
    DiagnosticLoggingStatus Status { get; }
    Task<DiagnosticLoggingStatus> SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default);
}

public interface IDiagnosticLoggingPreferenceStore
{
    Task<bool?> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(bool enabled, CancellationToken cancellationToken = default);
}

public sealed class DiagnosticLoggingPreference(IDiagnosticLoggingPreferenceStore store)
{
    public bool Enabled { get; private set; }

    public async Task<bool> LoadAsync(CancellationToken cancellationToken = default)
    {
        Enabled = await store.LoadAsync(cancellationToken) ?? false;
        return Enabled;
    }

    public async Task SetAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        await store.SaveAsync(enabled, cancellationToken);
        Enabled = enabled;
    }
}

public sealed class DiagnosticLoggingSettingsException(string message, Exception? innerException = null)
    : Exception(message, innerException);
