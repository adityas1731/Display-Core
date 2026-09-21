using System.Text.Json;
using DisplayCore.Application.Diagnostics;

namespace DisplayCore.Platform.Windows.Persistence;

public sealed class JsonDiagnosticLoggingPreferenceStore(string filePath) : IDiagnosticLoggingPreferenceStore
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DisplayCore", "diagnostics.json");

    private const int MaxBytes = 16 * 1024;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private sealed record Document(int SchemaVersion, bool Enabled);

    public async Task<bool?> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var path = Path.GetFullPath(filePath);
            if (!File.Exists(path)) return null;
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxBytes)
                throw new DiagnosticLoggingSettingsException("Diagnostic logging settings exceed the size limit.");
            var document = await JsonSerializer.DeserializeAsync<Document>(stream, Options, cancellationToken);
            if (document is null || document.SchemaVersion != 1)
                throw new DiagnosticLoggingSettingsException("Unsupported diagnostic logging settings schema.");
            return document.Enabled;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new DiagnosticLoggingSettingsException("Could not read diagnostic logging settings.", exception);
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
            throw new DiagnosticLoggingSettingsException("Could not save diagnostic logging settings.", exception);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
