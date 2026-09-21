using DisplayCore.Application.Diagnostics;
using DisplayCore.Application.Displays;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Core.Displays;
using DisplayCore.Platform.Windows.Diagnostics;
using DisplayCore.Platform.Windows.Persistence;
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
    public async Task Discovery_logs_each_native_warning_detail_at_the_application_boundary()
    {
        var logger = new RecordingLogger<DisplayDiscoveryService>();
        using var service = new DisplayDiscoveryService(new WarningSnapshotProvider(), new ChangeSource(), logger);

        await service.RefreshAsync();

        Assert.IsTrue(logger.Messages.Any(message => message.Contains(
            "Display discovery warning detail: Display 2: EDID base block unavailable", StringComparison.Ordinal)));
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
    public async Task Untrusted_identity_logs_route_evidence_states_and_exact_rejection_without_raw_device_keys()
    {
        var logger = new RecordingLogger<IdentityDisplayProvider>();
        var provider = new IdentityDisplayProvider(new SparseIdentitySnapshotProvider(), new RegistryStore(), logger);

        var snapshot = await provider.GetDisplaysAsync();

        Assert.AreEqual(IdentityConfidence.Probable, snapshot.Displays.Single().Identity?.Confidence);
        var message = logger.Messages.Single(entry => entry.Contains("Untrusted display identity", StringComparison.Ordinal));
        StringAssert.Contains(message, "display=Sparse Fixture");
        StringAssert.Contains(message, "sourceAdapter=source-luid");
        StringAssert.Contains(message, "targetAdapter=target-luid");
        StringAssert.Contains(message, "correlation=monitor-path-to-device-resolved");
        StringAssert.Contains(message, "textSerial:missing-or-invalid");
        StringAssert.Contains(message, "deviceInstance:available");
        StringAssert.Contains(message, "candidate=connection-dependent-device-key");
        StringAssert.Contains(message, "confidence=Probable");
        StringAssert.Contains(message, "rejection=New DisplayCore ID.");
        Assert.IsFalse(message.Contains("PRIVATE-DEVICE-INSTANCE", StringComparison.Ordinal));
        Assert.IsFalse(message.Contains("11111111-2222-3333-4444-555555555555", StringComparison.Ordinal));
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
    public async Task Missing_preference_defaults_to_off_and_saved_choice_round_trips()
    {
        var directory = Path.Combine(Path.GetTempPath(), "displaycore-diagnostic-preference-fixture",
            Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "diagnostics.json");
        try
        {
            var first = new DiagnosticLoggingPreference(new JsonDiagnosticLoggingPreferenceStore(path));

            Assert.IsFalse(await first.LoadAsync());
            Assert.IsFalse(File.Exists(path));

            await first.SetAsync(true);
            var restarted = new DiagnosticLoggingPreference(new JsonDiagnosticLoggingPreferenceStore(path));
            Assert.IsTrue(await restarted.LoadAsync());
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void Disabled_logging_does_not_create_a_directory_or_write_a_file()
    {
        var root = Path.Combine(Path.GetTempPath(), "displaycore-disabled-logging-fixture",
            Guid.NewGuid().ToString("N"));
        var directory = Path.Combine(root, "logs");
        try
        {
            using (var logging = DisplayCoreLogging.Create(directory, enabled: false))
            {
                Assert.IsFalse(logging.IsEnabled);
                logging.Factory.CreateLogger("Fixture").LogError("This event must remain a no-op.");
            }

            Assert.IsFalse(Directory.Exists(directory));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void Existing_loggers_follow_runtime_enablement_and_stop_immediately_when_disabled()
    {
        var directory = Path.Combine(Path.GetTempPath(), "displaycore-reloadable-logging-fixture",
            Guid.NewGuid().ToString("N"));
        try
        {
            using var logging = DisplayCoreLogging.Create(directory, enabled: false);
            var logger = logging.Factory.CreateLogger("ReloadableFixture");

            Assert.IsTrue(logging.SetEnabled(true));
            logger.LogInformation("enabled-event");
            Assert.IsTrue(logging.SetEnabled(false));
            logger.LogError("disabled-event");

            var entry = File.ReadAllText(Directory.GetFiles(directory, "displaycore-*.log").Single());
            StringAssert.Contains(entry, "enabled-event");
            Assert.IsFalse(entry.Contains("disabled-event", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task Diagnostic_setting_persists_opt_in_and_controls_the_live_logger()
    {
        var directory = Path.Combine(Path.GetTempPath(), "displaycore-diagnostic-setting-fixture",
            Guid.NewGuid().ToString("N"));
        try
        {
            var store = new PreferenceStore();
            var preference = new DiagnosticLoggingPreference(store);
            await preference.LoadAsync();
            using var logging = DisplayCoreLogging.Create(directory, enabled: false);
            var settings = new DiagnosticLoggingSettings(preference, logging);

            var enabled = await settings.SetEnabledAsync(true);
            Assert.IsTrue(enabled.Enabled);
            Assert.AreEqual(true, store.Value);
            Assert.IsTrue(logging.IsEnabled);

            var disabled = await settings.SetEnabledAsync(false);
            Assert.IsFalse(disabled.Enabled);
            Assert.AreEqual(false, store.Value);
            Assert.IsFalse(logging.IsEnabled);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task Failed_opt_in_persistence_never_enables_file_logging()
    {
        var directory = Path.Combine(Path.GetTempPath(), "displaycore-diagnostic-setting-failure-fixture",
            Guid.NewGuid().ToString("N"));
        try
        {
            var store = new PreferenceStore { ThrowOnSave = true };
            var preference = new DiagnosticLoggingPreference(store);
            using var logging = DisplayCoreLogging.Create(directory, enabled: false);
            var settings = new DiagnosticLoggingSettings(preference, logging);

            var status = await settings.SetEnabledAsync(true);

            Assert.IsFalse(status.Enabled);
            Assert.IsNotNull(status.Error);
            Assert.IsFalse(logging.IsEnabled);
            Assert.IsFalse(Directory.Exists(directory));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void Diagnostic_output_replaces_personal_paths_and_machine_identifiers()
    {
        var directory = Path.Combine(Path.GetTempPath(), "displaycore-private-logging-fixture",
            Guid.NewGuid().ToString("N"));
        try
        {
            using (var logging = DisplayCoreLogging.Create(directory))
            {
                var privatePath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DisplayCore", "private-fixture.txt");
                logging.Factory.CreateLogger("PrivacyFixture").LogInformation(
                    "Troubleshooting path={Path}; machine={Machine}; account={Account}.",
                    privatePath, Environment.MachineName, Environment.UserName);
            }

            var entry = File.ReadAllText(Directory.GetFiles(directory, "displaycore-*.log").Single());
            StringAssert.Contains(entry, "%LOCALAPPDATA%");
            StringAssert.Contains(entry, "<machine>");
            StringAssert.Contains(entry, "<user>");
            Assert.IsFalse(entry.Contains(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void Rolling_logger_retains_no_more_than_three_compact_files()
    {
        var directory = Path.Combine(Path.GetTempPath(), "displaycore-bounded-logging-fixture",
            Guid.NewGuid().ToString("N"));
        try
        {
            using (var logging = DisplayCoreLogging.Create(directory))
            {
                var logger = logging.Factory.CreateLogger("BoundedFixture");
                var payload = new string('x', 600_000);
                for (var index = 0; index < 8; index++)
                    logger.LogInformation("chunk={Chunk}; payload={Payload}", index, payload);
            }

            var files = Directory.GetFiles(directory, "displaycore-*.log");
            Assert.IsTrue(files.Length <= DisplayCoreLogging.RetainedFileCountLimit,
                $"Expected no more than {DisplayCoreLogging.RetainedFileCountLimit} files; found {files.Length}.");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void Enabling_logging_immediately_prunes_legacy_history_and_oversized_files()
    {
        var directory = Path.Combine(Path.GetTempPath(), "displaycore-legacy-logging-fixture",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            for (var index = 0; index < 6; index++)
            {
                var path = Path.Combine(directory, $"displaycore-2026010{index + 1}.log");
                File.WriteAllText(path, index == 5
                    ? new string('x', checked((int)DisplayCoreLogging.FileSizeLimit + 1))
                    : $"legacy-{index}");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(index - 6));
            }

            using (var logging = DisplayCoreLogging.Create(directory))
                logging.Factory.CreateLogger("PruningFixture").LogInformation("current-session");

            var files = Directory.GetFiles(directory, "displaycore-*.log");
            Assert.IsTrue(files.Length <= DisplayCoreLogging.RetainedFileCountLimit);
            Assert.IsFalse(files.Any(file => new FileInfo(file).Length > DisplayCoreLogging.FileSizeLimit));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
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

    private sealed class PreferenceStore : IDiagnosticLoggingPreferenceStore
    {
        public bool? Value { get; private set; }
        public bool ThrowOnSave { get; init; }
        public Task<bool?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Value);
        public Task SaveAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            if (ThrowOnSave)
                throw new DiagnosticLoggingSettingsException("Diagnostic preference save fixture failed.");
            Value = enabled;
            return Task.CompletedTask;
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

    private sealed class WarningSnapshotProvider : IDisplayProvider
    {
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DisplaySnapshot(DateTimeOffset.UtcNow, [],
                ["Display 2: EDID base block unavailable"]));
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

    private sealed class SparseIdentitySnapshotProvider : IDisplayProvider
    {
        public Task<DisplaySnapshot> GetDisplaysAsync(CancellationToken cancellationToken = default)
        {
            var display = new DetectedDisplay(2, "Sparse Fixture", "monitor-path", true, false,
                new(2560, 1440), new(60, 1), new(1920, 0), DisplayOrientation.Landscape,
                DisplayConnection.DisplayPort, "TST", "1234");
            var evidence = new DisplayIdentityEvidence
            {
                Manufacturer = "TST",
                Product = "1234",
                DeviceInstanceId = "PRIVATE-DEVICE-INSTANCE",
                ContainerId = "11111111-2222-3333-4444-555555555555",
                HardwareIds = ["MONITOR\\TST1234"],
                MonitorPathCorrelated = true
            };
            var connection = new DisplayConnectionEvidence(DisplayConnection.DisplayPort, "monitor-path",
                "adapter-path", "target-luid", "DISPLAY2", 2, 7, 0)
            {
                SourceAdapterId = "source-luid"
            };
            return Task.FromResult(new DisplaySnapshot(DateTimeOffset.UtcNow,
                [new DisplayEntry(display, []) { IdentityEvidence = evidence, ConnectionEvidence = connection }], []));
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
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
