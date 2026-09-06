using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Core.Displays;
using DisplayCore.Platform.Windows.Diagnostics;
using Microsoft.Extensions.Logging;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class DiagnosticLoggingTests
{
    [TestMethod]
    public void Failure_isolated_logger_swallows_log_enablement_scope_and_scope_disposal_failures()
    {
        var logger = FailureIsolatedLogger.Wrap(new ThrowingLogger<DiagnosticLoggingTests>());

        Assert.IsFalse(logger.IsEnabled(LogLevel.Information));
        using var scope = logger.BeginScope("fixture");
        logger.LogInformation("Operational flow continues.");
    }

    [TestMethod]
    public async Task Throwing_logger_cannot_prevent_display_discovery()
    {
        var provider = new SnapshotProvider();
        using var service = new DisplayDiscoveryService(provider, new ChangeSource(),
            new ThrowingLogger<DisplayDiscoveryService>());

        var snapshot = await service.RefreshAsync();

        Assert.AreEqual(1, provider.Calls);
        Assert.AreEqual(1, snapshot.Displays.Count);
    }

    [TestMethod]
    public async Task Throwing_logger_cannot_prevent_persistent_identity_save()
    {
        var store = new RegistryStore();
        var provider = new IdentityDisplayProvider(new IdentitySnapshotProvider(), store,
            new ThrowingLogger<IdentityDisplayProvider>());

        var snapshot = await provider.GetDisplaysAsync();

        Assert.AreEqual(1, store.Saves);
        Assert.AreEqual(1, store.Items.Length);
        Assert.IsNotNull(snapshot.Displays.Single().Identity?.Id);
    }

    [TestMethod]
    public void Throwing_logger_cannot_prevent_wallpaper_convergence_from_starting_or_raising_change()
    {
        var native = new ChangeSource();
        using var refresh = new WallpaperRefreshSource(native, logger: new ThrowingLogger<WallpaperRefreshSource>());
        var changes = 0;
        refresh.Changed += (_, _) => changes++;

        native.Raise();

        Assert.AreEqual(1, changes);
    }

    [TestMethod]
    public void Log_directory_resolves_below_local_application_data()
    {
        var localApplicationData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var actual = DisplayCoreLogPaths.DefaultDirectory;

        Assert.AreEqual(Path.Combine(Path.GetFullPath(localApplicationData), "DisplayCore", "logs"), actual);
        Assert.IsTrue(actual.StartsWith(Path.GetFullPath(localApplicationData), StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void Log_directory_resolution_is_deterministic_without_creating_it()
    {
        var root = Path.Combine(Path.GetTempPath(), "displaycore-logging-path-fixture", Guid.NewGuid().ToString("N"));

        var actual = DisplayCoreLogPaths.Resolve(root);

        Assert.AreEqual(Path.Combine(Path.GetFullPath(root), "DisplayCore", "logs"), actual);
        Assert.IsFalse(Directory.Exists(root));
    }

    [TestMethod]
    public void Logging_initialization_failure_returns_a_safe_no_op_factory()
    {
        var blockingFile = Path.GetTempFileName();
        try
        {
            using var logging = DisplayCoreLogging.Create(Path.Combine(blockingFile, "logs"));

            Assert.IsNotNull(logging.InitializationError);
            logging.Factory.CreateLogger("Fixture").LogInformation("Application functionality continues.");
        }
        finally
        {
            File.Delete(blockingFile);
        }
    }

    [TestMethod]
    public void Rolling_file_logger_writes_human_readable_session_category_and_structured_message()
    {
        var directory = Path.Combine(Path.GetTempPath(), "displaycore-logging-fixture", Guid.NewGuid().ToString("N"));
        try
        {
            string sessionId;
            using (var logging = DisplayCoreLogging.Create(directory))
            {
                Assert.IsNull(logging.InitializationError);
                sessionId = logging.SessionId;
                logging.Factory.CreateLogger("DisplayProfileFixture").LogInformation(
                    "PROFILE txn={TransactionId} profile={ProfileName} outcome={Outcome}.",
                    "txn-safe-01", "main", "RolledBack");
            }

            var logFile = Directory.GetFiles(directory, "displaycore-*.log").Single();
            var entry = File.ReadAllText(logFile);
            Console.WriteLine(entry.TrimEnd());
            StringAssert.Contains(entry, "[INF]");
            StringAssert.Contains(entry, $"[session:{sessionId}]");
            StringAssert.Contains(entry, "[DisplayProfileFixture]");
            StringAssert.Contains(entry, "PROFILE txn=txn-safe-01 profile=main outcome=RolledBack.");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class ThrowingLogger<T> : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => new ThrowingScope();
        public bool IsEnabled(LogLevel logLevel) => throw new InvalidOperationException("IsEnabled fixture");
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => throw new InvalidOperationException("Log fixture");

        private sealed class ThrowingScope : IDisposable
        {
            public void Dispose() => throw new InvalidOperationException("Scope disposal fixture");
        }
    }

    private sealed class SnapshotProvider : IDisplayProvider
    {
        public int Calls { get; private set; }
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            var display = new DetectedDisplay(1, "Fixture", "fixture", true, true, new(1920, 1080),
                new(60, 1), new(0, 0), DisplayOrientation.Landscape, DisplayConnection.Internal, null, null);
            return Task.FromResult(new DisplaySnapshot(DateTimeOffset.UtcNow, [new(display, [])], []));
        }
    }

    private sealed class ChangeSource : IDisplayChangeSource
    {
        public event EventHandler? Changed;
        public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
        public void Dispose() { }
    }

    private sealed class IdentitySnapshotProvider : IDisplayProvider
    {
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
        {
            var display = new DetectedDisplay(1, "Identity Fixture", "fixture", true, true, new(1920, 1080),
                new(60, 1), new(0, 0), DisplayOrientation.Landscape, DisplayConnection.DisplayPort, "TST", "LOG");
            var evidence = new DisplayIdentityEvidence
                { Manufacturer = "TST", Product = "LOG", SerialNumber = "UNIQUE-LOGGER-FIXTURE" };
            return Task.FromResult(new DisplaySnapshot(DateTimeOffset.UtcNow,
                [new DisplayEntry(display, []) { IdentityEvidence = evidence }], []));
        }
    }

    private sealed class RegistryStore : IDisplayRegistryStore, IDisplayRegistrySession
    {
        public KnownDisplay[] Items { get; private set; } = [];
        public int Saves { get; private set; }
        public IReadOnlyList<KnownDisplay> Displays => Items;
        public Task<IDisplayRegistrySession> OpenAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IDisplayRegistrySession>(this);
        public Task SaveAsync(IReadOnlyList<KnownDisplay> displays, CancellationToken cancellationToken = default)
        {
            Items = displays.ToArray();
            Saves++;
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
