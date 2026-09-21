using DisplayCore.Application.Wallpapers;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace DisplayCore.Platform.Windows.Wallpapers;

public sealed class WindowsWallpaperImageCatalog : IWallpaperImageCatalog
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff" };
    private readonly Func<string, EnumerationOptions, IEnumerable<string>> _enumerateFiles;

    public WindowsWallpaperImageCatalog()
        : this((path, options) => Directory.EnumerateFiles(path, "*", options)) { }

    internal WindowsWallpaperImageCatalog(
        Func<string, EnumerationOptions, IEnumerable<string>> enumerateFiles) =>
        _enumerateFiles = enumerateFiles ?? throw new ArgumentNullException(nameof(enumerateFiles));

    public bool FileExists(string path) => File.Exists(path);
    public bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path));

    public async Task<WallpaperImageMetadata> InspectAsync(string path,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            if (!IsSupported(fullPath) || !File.Exists(fullPath))
                throw new WallpaperLibraryException("The image is unsupported or unavailable.");
            cancellationToken.ThrowIfCancellationRequested();
            var file = await StorageFile.GetFileFromPathAsync(fullPath);
            using var stream = await file.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            cancellationToken.ThrowIfCancellationRequested();
            if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0)
                throw new WallpaperLibraryException("The image has invalid dimensions.");
            return new(fullPath, Path.GetFileName(fullPath), decoder.PixelWidth, decoder.PixelHeight);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (WallpaperLibraryException) { throw; }
        catch (Exception exception)
        { throw new WallpaperLibraryException("Could not inspect the wallpaper image.", exception); }
    }

    public Task<IReadOnlyList<string>> FindInFolderAsync(string path,
        CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<string>>(() =>
    {
        var folder = Path.GetFullPath(path);
        if (!Directory.Exists(folder)) throw new WallpaperLibraryException("The selected folder is unavailable.");
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = System.IO.FileAttributes.ReparsePoint
        };
        var supported = new List<string>();
        foreach (var file in _enumerateFiles(folder, options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsSupported(file)) supported.Add(file);
        }
        cancellationToken.ThrowIfCancellationRequested();
        supported.Sort(StringComparer.OrdinalIgnoreCase);
        return supported;
    }, cancellationToken);
}
