using System.Diagnostics;
using DisplayCore.Application.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog;
using Serilog.Extensions.Logging;

namespace DisplayCore.Platform.Windows.Diagnostics;

public sealed class DisplayCoreLogging : IDisposable
{
    private const long FileSizeLimit = 10 * 1024 * 1024;
    private readonly ILoggerFactory _factory;

    private DisplayCoreLogging(ILoggerFactory factory, string directory, string sessionId,
        string? initializationError)
    {
        _factory = factory;
        Directory = directory;
        SessionId = sessionId;
        InitializationError = initializationError;
    }

    public ILoggerFactory Factory => _factory;
    public string Directory { get; }
    public string SessionId { get; }
    public string? InitializationError { get; }

    public static DisplayCoreLogging Create() => CreateCore(null);

    internal static DisplayCoreLogging Create(string directory) => CreateCore(directory);

    private static DisplayCoreLogging CreateCore(string? directory)
    {
        var sessionId = Guid.NewGuid().ToString("N")[..8];
        var resolvedDirectory = directory ?? string.Empty;
        try
        {
            resolvedDirectory = Path.GetFullPath(directory ?? DisplayCoreLogPaths.DefaultDirectory);
            System.IO.Directory.CreateDirectory(resolvedDirectory);
            var configuration = new LoggerConfiguration()
                .Enrich.WithProperty("SessionId", sessionId);
#if DEBUG
            configuration.MinimumLevel.Debug();
#else
            configuration.MinimumLevel.Information();
#endif
            var logger = configuration.WriteTo.File(
                    Path.Combine(resolvedDirectory, "displaycore-.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 7,
                    fileSizeLimitBytes: FileSizeLimit,
                    rollOnFileSizeLimit: true,
                    buffered: true,
                    flushToDiskInterval: TimeSpan.FromSeconds(2),
                    outputTemplate:
                    "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [session:{SessionId}] [{SourceContext}] {Message:lj}{NewLine}{Exception}")
                .CreateLogger();
            return new(new FailureIsolatedLoggerFactory(new SerilogLoggerFactory(logger, dispose: true)),
                resolvedDirectory, sessionId, null);
        }
        catch (Exception exception)
        {
            try { Debug.WriteLine($"DisplayCore logging initialization failed: {exception}"); }
            catch { }
            return new(new FailureIsolatedLoggerFactory(NullLoggerFactory.Instance), resolvedDirectory, sessionId,
                exception.Message);
        }
    }

    public void Dispose() => _factory.Dispose();
}
