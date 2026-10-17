using System.Text.Json;
using System.Text.Json.Serialization;
using DisplayCore.Application.Remote;

namespace DisplayCore.Platform.Windows.Persistence;

public sealed class JsonRemoteControlStore(string filePath) : IRemoteControlStore
{
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "DisplayCore", "remote-control.json");
    private const int MaxBytes = 256 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    { WriteIndented = true, MaxDepth = 8, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    public async Task<RemotePreferences?> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var path = Path.GetFullPath(filePath);
            if (!File.Exists(path)) return null;
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxBytes) throw new RemoteControlException("Remote settings exceed the size limit.");
            var document = await JsonSerializer.DeserializeAsync<RemotePreferences>(stream, Options, cancellationToken);
            if (document is null || document.SchemaVersion != 1)
                throw new RemoteControlException("Unsupported Remote Control settings schema.");
            return document;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        { throw new RemoteControlException("Could not read Remote Control settings.", exception); }
    }
    public async Task SaveAsync(RemotePreferences preferences, CancellationToken cancellationToken = default)
    {
        var path = Path.GetFullPath(filePath);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(preferences, Options);
            if (bytes.Length > MaxBytes) throw new RemoteControlException("Remote settings exceed the size limit.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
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
        { throw new RemoteControlException("Could not save Remote Control settings.", exception); }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
