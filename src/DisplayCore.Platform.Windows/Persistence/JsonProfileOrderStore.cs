using System.Text.Json;
using DisplayCore.Application.Presentation;

namespace DisplayCore.Platform.Windows.Persistence;

public sealed class JsonProfileOrderStore(string filePath) : IProfileOrderStore
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DisplayCore", "profile-order.json");
    private const int MaxBytes = 64 * 1024;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private sealed record Document(int SchemaVersion, Guid[] ProfileIds);

    public async Task<IReadOnlyList<Guid>> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var path = Path.GetFullPath(filePath);
            if (!File.Exists(path)) return [];
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxBytes) throw new ProfileOrderException("Profile order exceeds the size limit.");
            var document = await JsonSerializer.DeserializeAsync<Document>(stream, Options, cancellationToken);
            if (document is null || document.SchemaVersion != 1)
                throw new ProfileOrderException("Unsupported profile order schema.");
            ProfileOrderPreferences.Validate(document.ProfileIds);
            return Array.AsReadOnly(document.ProfileIds);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        { throw new ProfileOrderException("Could not read the profile order.", exception); }
    }

    public async Task SaveAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default)
    {
        ProfileOrderPreferences.Validate(ids);
        var path = Path.GetFullPath(filePath);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, ids.ToArray()), Options);
            if (bytes.Length > MaxBytes) throw new ProfileOrderException("Profile order exceeds the size limit.");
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
        { throw new ProfileOrderException("Could not save the profile order.", exception); }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
