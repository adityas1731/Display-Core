using System.Text.Json;
using DisplayCore.Application.Profiles;
using DisplayCore.Core.Profiles;

namespace DisplayCore.Platform.Windows.Persistence;

public sealed class JsonDisplayProfileStore(string filePath) : IDisplayProfileStore
{
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DisplayCore", "profiles.json");
    private const int MaxBytes = 4 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, IgnoreReadOnlyProperties = true };
    private sealed record Document(int SchemaVersion, DisplayProfile[] Profiles);

    public async Task<IDisplayProfileStoreSession> OpenAsync(CancellationToken cancellationToken = default)
    {
        FileStream? ownership = null;
        try
        {
            var path = Path.GetFullPath(filePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            for (var attempt = 0; ownership is null; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try { ownership = new(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) when (attempt < 20) { await Task.Delay(100, cancellationToken); }
            }
            DisplayProfile[] profiles = [];
            if (File.Exists(path))
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length > MaxBytes) throw new DisplayProfileException("Profile registry exceeds the size limit; original preserved.");
                var document = await JsonSerializer.DeserializeAsync<Document>(stream, Options, cancellationToken);
                if (document is null || document.SchemaVersion != 1)
                    throw new DisplayProfileException("Unsupported profile registry schema; original preserved.");
                Validate(document.Profiles);
                profiles = document.Profiles;
            }
            return new Session(path, ownership, profiles);
        }
        catch (Exception exception)
        {
            ownership?.Dispose();
            if (exception is IOException or UnauthorizedAccessException or JsonException)
                throw new DisplayProfileException("Cannot read/lock profile registry; original preserved. " + exception.Message, exception);
            throw;
        }
    }

    private static void Validate(IReadOnlyList<DisplayProfile>? profiles)
    {
        if (profiles is null || profiles.Count > 256 || profiles.Any(profile => profile is null
            || DisplayProfileValidator.Validate(profile).Count > 0)
            || profiles.Select(profile => profile.Id).Distinct().Count() != profiles.Count
            || profiles.Select(profile => profile.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != profiles.Count)
            throw new DisplayProfileException("Invalid profile registry content; original preserved.");
    }

    private sealed class Session(string path, FileStream ownership, DisplayProfile[] profiles) : IDisplayProfileStoreSession
    {
        private bool _disposed;
        public IReadOnlyList<DisplayProfile> Profiles { get; } = Array.AsReadOnly(profiles);

        public async Task SaveAsync(IReadOnlyList<DisplayProfile> updated, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Validate(updated);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, updated.ToArray()), Options);
                if (bytes.Length > MaxBytes) throw new DisplayProfileException("Profile registry exceeds the size limit; save cancelled.");
                await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await stream.WriteAsync(bytes, cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                    stream.Flush(flushToDisk: true);
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(path)) File.Replace(temporary, path, path + ".bak");
                else File.Move(temporary, path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                throw new DisplayProfileException("Cannot save profile registry; original preserved. " + exception.Message, exception);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        public ValueTask DisposeAsync() { _disposed = true; return ownership.DisposeAsync(); }
    }
}
