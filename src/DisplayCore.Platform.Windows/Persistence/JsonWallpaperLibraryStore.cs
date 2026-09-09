using System.Text.Json;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Core.Wallpapers;

namespace DisplayCore.Platform.Windows.Persistence;

public sealed class JsonWallpaperLibraryStore(string filePath) : IWallpaperLibraryStore
{
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "DisplayCore", "wallpaper-library.json");
    private const int MaxBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private sealed record Document(int SchemaVersion, WallpaperLibraryItem[] Items);

    public async Task<IReadOnlyList<WallpaperLibraryItem>> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var path = Path.GetFullPath(filePath);
            if (!File.Exists(path)) return [];
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxBytes) throw new WallpaperLibraryException("Wallpaper library exceeds the size limit.");
            var document = await JsonSerializer.DeserializeAsync<Document>(stream, Options, cancellationToken);
            if (document is null || document.SchemaVersion != 1)
                throw new WallpaperLibraryException("Unsupported wallpaper library schema.");
            Validate(document.Items);
            return Array.AsReadOnly(document.Items);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        { throw new WallpaperLibraryException("Could not read the wallpaper library.", exception); }
    }

    public async Task SaveAsync(IReadOnlyList<WallpaperLibraryItem> items,
        CancellationToken cancellationToken = default)
    {
        Validate(items);
        var path = Path.GetFullPath(filePath);
        var directory = Path.GetDirectoryName(path)!;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, items.ToArray()), Options);
            if (bytes.Length > MaxBytes) throw new WallpaperLibraryException("Wallpaper library exceeds the size limit.");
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
        { throw new WallpaperLibraryException("Could not save the wallpaper library.", exception); }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void Validate(IReadOnlyList<WallpaperLibraryItem>? items)
    {
        if (items is null || items.Count > 10000 || items.Any(item => item is null || item.Id == Guid.Empty
            || !Path.IsPathFullyQualified(item.Path) || string.IsNullOrWhiteSpace(item.FileName)
            || item.FileName.Length > 1024 || item.Path.Length > 32767 || item.Path.Contains('\0')
            || item.Width == 0 || item.Height == 0 || item.ImportedAt == default)
            || items.Select(item => item.Id).Distinct().Count() != items.Count
            || items.Select(item => item.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != items.Count)
            throw new WallpaperLibraryException("Wallpaper library state is invalid; original preserved.");
    }
}
