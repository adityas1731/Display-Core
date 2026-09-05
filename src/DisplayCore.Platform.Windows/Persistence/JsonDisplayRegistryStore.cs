using System.Text.Json;
using System.Text.Json.Serialization;
using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;

namespace DisplayCore.Platform.Windows.Persistence;

public sealed class JsonDisplayRegistryStore(string filePath) : IDisplayRegistryStore
{
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DisplayCore", "displays.json");
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
    private const int MaxBytes = 4 * 1024 * 1024;
    private sealed record Document(int SchemaVersion, KnownDisplay[] Displays);

    public async Task<IDisplayRegistrySession> OpenAsync(CancellationToken cancellationToken = default)
    {
        FileStream? ownership = null;
        try
        {
            var path = Path.GetFullPath(filePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // FileShare.None is process-wide ownership. A crash releases the handle; the empty lock file can remain.
            for (var attempt = 0; ownership is null; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try { ownership = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) when (attempt < 20) { await Task.Delay(100, cancellationToken); }
            }
            KnownDisplay[] displays = [];
            if (File.Exists(path))
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length > MaxBytes) throw new DisplayRegistryException("Display registry exceeds the size limit; the original file was preserved.");
                var document = await JsonSerializer.DeserializeAsync<Document>(stream, Options, cancellationToken);
                if (document is null || document.SchemaVersion != 1)
                    throw new DisplayRegistryException("Unsupported display registry schema; the original file was preserved.");
                Validate(document.Displays);
                displays = document.Displays;
            }
            return new Session(path, ownership, displays);
        }
        catch (Exception exception)
        {
            ownership?.Dispose();
            if (exception is IOException or UnauthorizedAccessException or JsonException)
                throw new DisplayRegistryException("Cannot read/lock the display registry. No identities were changed. " + exception.Message, exception);
            throw;
        }
    }

    private static void Validate(IReadOnlyList<KnownDisplay>? displays)
    {
        if (displays is null || displays.Count > 4096 || displays.Any(d => d is null || d.Id.Value == Guid.Empty
            || d.Evidence is null || d.Evidence.HardwareIds is null || d.FriendlyName is null
            || !Enum.IsDefined(d.Confidence) || d.FirstSeen == default || d.LastSeen < d.FirstSeen)
            || displays.Select(d => d.Id).Distinct().Count() != displays.Count)
            throw new DisplayRegistryException("Invalid display registry content; the original file was preserved.");
    }

    private sealed class Session(string path, FileStream ownership, KnownDisplay[] displays) : IDisplayRegistrySession
    {
        private bool _disposed;
        public IReadOnlyList<KnownDisplay> Displays { get; } = Array.AsReadOnly(displays);

        public async Task SaveAsync(IReadOnlyList<KnownDisplay> updated, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Validate(updated);
            var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, updated.ToArray()), Options);
                if (bytes.Length > MaxBytes) throw new DisplayRegistryException("Display registry exceeds the size limit; save cancelled.");
                await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await stream.WriteAsync(bytes, cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                    stream.Flush(flushToDisk: true);
                }
                cancellationToken.ThrowIfCancellationRequested();
                // Same-directory replacement keeps a complete previous generation. Never delete the destination first.
                if (File.Exists(path)) File.Replace(temporaryPath, path, path + ".bak");
                else File.Move(temporaryPath, path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                throw new DisplayRegistryException("Cannot save the display registry; no unpersisted IDs will be exposed. " + exception.Message, exception);
            }
            finally
            {
                try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
                catch (IOException) { /* A complete temporary file is harmless and never loaded. */ }
                catch (UnauthorizedAccessException) { }
            }
        }

        public ValueTask DisposeAsync()
        {
            _disposed = true;
            return ownership.DisposeAsync();
        }
    }
}
