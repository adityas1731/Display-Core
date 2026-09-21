using System.Text.Json;
using DisplayCore.Application.Background;

namespace DisplayCore.Platform.Windows.Persistence;

public sealed class JsonStartMinimizedPreferenceStore(string filePath) : IStartMinimizedPreferenceStore
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DisplayCore", "startup.json");

    private const int MaxBytes = 16 * 1024;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private sealed record Document(int SchemaVersion, bool StartMinimized);

    public async Task<bool?> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var path = Path.GetFullPath(filePath);
            if (!File.Exists(path)) return null;
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxBytes)
                throw new StartMinimizedSettingsException("Startup behavior settings exceed the size limit.");
            var document = await JsonSerializer.DeserializeAsync<Document>(stream, Options, cancellationToken);
            if (document is null || document.SchemaVersion != 1)
                throw new StartMinimizedSettingsException("Unsupported startup behavior settings schema.");
            return document.StartMinimized;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new StartMinimizedSettingsException("Could not read startup behavior settings.", exception);
        }
    }

    public async Task SaveAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        var path = Path.GetFullPath(filePath);
        var directory = Path.GetDirectoryName(path)!;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, enabled), Options);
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
            throw new StartMinimizedSettingsException("Could not save startup behavior settings.", exception);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
