using DisplayCore.Application.Diagnostics;

namespace DisplayCore.Platform.Windows.Diagnostics;

public sealed class DiagnosticLoggingSettings(
    DiagnosticLoggingPreference preference,
    DisplayCoreLogging logging,
    string? initialError = null) : IDiagnosticLoggingSettings
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _preferenceError = initialError;

    public DiagnosticLoggingStatus Status => new(logging.IsEnabled,
        _preferenceError ?? logging.InitializationError);

    public async Task<DiagnosticLoggingStatus> SetEnabledAsync(bool enabled,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (enabled)
            {
                try
                {
                    await preference.SetAsync(true, cancellationToken);
                    _preferenceError = null;
                }
                catch (DiagnosticLoggingSettingsException exception)
                {
                    _preferenceError = exception.Message;
                    return Status;
                }

                if (logging.SetEnabled(true)) return Status;
                try { await preference.SetAsync(false, cancellationToken); }
                catch (DiagnosticLoggingSettingsException exception) { _preferenceError = exception.Message; }
                return Status;
            }

            try
            {
                await preference.SetAsync(false, cancellationToken);
                _preferenceError = null;
                logging.SetEnabled(false);
                return Status;
            }
            catch (DiagnosticLoggingSettingsException exception)
            {
                _preferenceError = exception.Message;
                return Status;
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
