using System.Diagnostics;
using System.Globalization;
using DisplayCore.Application.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Serilog.Formatting;
using Serilog.Formatting.Display;

namespace DisplayCore.Platform.Windows.Diagnostics;

public sealed class DisplayCoreLogging : IDisposable
{
    internal const long FileSizeLimit = 1024 * 1024;
    internal const int RetainedFileCountLimit = 3;
    private readonly object _gate = new();
    private readonly ReloadableLoggerFactory _reloadable = new();
    private readonly ILoggerFactory _factory;
    private bool _disposed;

    private DisplayCoreLogging(string directory, string sessionId, bool enabled)
    {
        Directory = directory;
        SessionId = sessionId;
        _factory = new FailureIsolatedLoggerFactory(_reloadable);
        if (enabled) SetEnabled(true);
    }

    public ILoggerFactory Factory => _factory;
    public string Directory { get; }
    public string SessionId { get; }
    public string? InitializationError { get; private set; }
    public bool IsEnabled { get; private set; }

    public static DisplayCoreLogging Create(bool enabled = true) => CreateCore(null, enabled);

    internal static DisplayCoreLogging Create(string directory, bool enabled = true) => CreateCore(directory, enabled);

    private static DisplayCoreLogging CreateCore(string? directory, bool enabled)
    {
        var resolvedDirectory = Path.GetFullPath(directory ?? DisplayCoreLogPaths.DefaultDirectory);
        return new DisplayCoreLogging(resolvedDirectory, Guid.NewGuid().ToString("N")[..8], enabled);
    }

    public bool SetEnabled(bool enabled)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!enabled)
            {
                _reloadable.Replace(NullLoggerFactory.Instance);
                IsEnabled = false;
                InitializationError = null;
                return true;
            }
            if (IsEnabled) return true;

            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                PruneLegacyLogs(Directory);
                var formatter = new PrivacySafeTextFormatter(
                    "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [session:{SessionId}] [{SourceContext}] {Message:lj}{NewLine}{Exception}");
                var logger = new LoggerConfiguration()
                    .MinimumLevel.Information()
                    .Enrich.WithProperty("SessionId", SessionId)
                    .WriteTo.File(
                        formatter,
                        Path.Combine(Directory, "displaycore-.log"),
                        rollingInterval: RollingInterval.Day,
                        retainedFileCountLimit: RetainedFileCountLimit,
                        fileSizeLimitBytes: FileSizeLimit,
                        rollOnFileSizeLimit: true,
                        buffered: true,
                        flushToDiskInterval: TimeSpan.FromSeconds(2))
                    .CreateLogger();
                _reloadable.Replace(new SerilogLoggerFactory(logger, dispose: true));
                IsEnabled = true;
                InitializationError = null;
                return true;
            }
            catch (Exception exception)
            {
                try { Debug.WriteLine($"DisplayCore logging initialization failed: {exception}"); }
                catch { }
                _reloadable.Replace(NullLoggerFactory.Instance);
                IsEnabled = false;
                InitializationError = exception.Message;
                return false;
            }
        }
    }

    private static void PruneLegacyLogs(string directory)
    {
        try
        {
            var files = new DirectoryInfo(directory).EnumerateFiles("displaycore-*.log")
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ThenByDescending(file => file.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (var oversized in files.Where(file => file.Length > FileSizeLimit)) TryDelete(oversized);
            files = new DirectoryInfo(directory).EnumerateFiles("displaycore-*.log")
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ThenByDescending(file => file.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (var stale in files.Skip(RetainedFileCountLimit - 1)) TryDelete(stale);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDelete(FileInfo file)
    {
        try { file.Delete(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            IsEnabled = false;
            _factory.Dispose();
        }
    }

    private sealed class ReloadableLoggerFactory : ILoggerFactory
    {
        private FactoryState _state = new(NullLoggerFactory.Instance, 0);
        private bool _disposed;

        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) =>
            new ReloadableLogger(this, categoryName);

        public void AddProvider(ILoggerProvider provider)
        {
            ArgumentNullException.ThrowIfNull(provider);
            Snapshot.Factory.AddProvider(provider);
        }

        public void Replace(ILoggerFactory factory)
        {
            ArgumentNullException.ThrowIfNull(factory);
            if (_disposed)
            {
                if (!ReferenceEquals(factory, NullLoggerFactory.Instance)) factory.Dispose();
                return;
            }
            var snapshot = Snapshot;
            var previous = Interlocked.Exchange(ref _state, new(factory, snapshot.Generation + 1));
            if (!ReferenceEquals(previous.Factory, NullLoggerFactory.Instance)
                && !ReferenceEquals(previous.Factory, factory))
                previous.Factory.Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            var snapshot = Snapshot;
            var previous = Interlocked.Exchange(ref _state,
                new(NullLoggerFactory.Instance, snapshot.Generation + 1));
            if (!ReferenceEquals(previous.Factory, NullLoggerFactory.Instance)) previous.Factory.Dispose();
        }

        private FactoryState Snapshot => Volatile.Read(ref _state);

        private sealed record FactoryState(ILoggerFactory Factory, int Generation);

        private sealed class ReloadableLogger(ReloadableLoggerFactory owner, string categoryName)
            : Microsoft.Extensions.Logging.ILogger
        {
            private Microsoft.Extensions.Logging.ILogger _logger = NullLogger.Instance;
            private int _generation = -1;

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => Resolve().BeginScope(state);
            public bool IsEnabled(LogLevel logLevel) => Resolve().IsEnabled(logLevel);
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                Resolve().Log(logLevel, eventId, state, exception, formatter);

            private Microsoft.Extensions.Logging.ILogger Resolve()
            {
                var snapshot = owner.Snapshot;
                if (_generation == snapshot.Generation) return _logger;
                _logger = snapshot.Factory.CreateLogger(categoryName);
                _generation = snapshot.Generation;
                return _logger;
            }
        }
    }

    private sealed class PrivacySafeTextFormatter(string outputTemplate) : ITextFormatter
    {
        private readonly MessageTemplateTextFormatter _inner = new(outputTemplate, CultureInfo.InvariantCulture);
        private readonly (string Value, string Replacement)[] _replacements = CreateReplacements();

        public void Format(LogEvent logEvent, TextWriter output)
        {
            using var rendered = new StringWriter(CultureInfo.InvariantCulture);
            _inner.Format(logEvent, rendered);
            var text = rendered.ToString();
            foreach (var replacement in _replacements)
                text = text.Replace(replacement.Value, replacement.Replacement,
                    StringComparison.OrdinalIgnoreCase);
            output.Write(text);
        }

        private static (string Value, string Replacement)[] CreateReplacements()
        {
            var values = new[]
            {
                (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "%LOCALAPPDATA%"),
                (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "%USERPROFILE%"),
                (Environment.MachineName, "<machine>"),
                (Environment.UserName, "<user>")
            };
            return values.Where(item => !string.IsNullOrWhiteSpace(item.Item1))
                .OrderByDescending(item => item.Item1.Length)
                .ToArray();
        }
    }
}
