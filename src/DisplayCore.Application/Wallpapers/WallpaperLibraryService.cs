using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Wallpapers;

namespace DisplayCore.Application.Wallpapers;

public enum WallpaperOrientationFilter { All, Landscape, Portrait, Square }
public sealed record WallpaperImageMetadata(string Path, string FileName, uint Width, uint Height);
public sealed record WallpaperLibraryEntry(WallpaperLibraryItem Item, bool IsAvailable);
public sealed record WallpaperImportResult(int Added, int AlreadyImported, int Unsupported, IReadOnlyList<string> Failed);
public sealed record WallpaperApplyResult(bool Succeeded, string Message);

public interface IWallpaperImageCatalog
{
    bool FileExists(string path);
    bool IsSupported(string path);
    Task<WallpaperImageMetadata> InspectAsync(string path, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> FindInFolderAsync(string path, CancellationToken cancellationToken = default);
}

public interface IWallpaperLibraryStore
{
    Task<IReadOnlyList<WallpaperLibraryItem>> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(IReadOnlyList<WallpaperLibraryItem> items, CancellationToken cancellationToken = default);
}

public sealed class WallpaperLibraryException(string message, Exception? innerException = null)
    : Exception(message, innerException);

public sealed class WallpaperLibraryService(IWallpaperLibraryStore store, IWallpaperImageCatalog files,
    TimeProvider? timeProvider = null)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private WallpaperLibraryItem[] _items = [];

    public IReadOnlyList<WallpaperLibraryEntry> Items => Search();

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try { _items = (await store.LoadAsync(cancellationToken)).ToArray(); }
        finally { _gate.Release(); }
    }

    public async Task<WallpaperImportResult> ImportFilesAsync(IEnumerable<string> paths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var updated = _items.ToList();
            var known = updated.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var added = 0;
            var existing = 0;
            var unsupported = 0;
            var failed = new List<string>();
            foreach (var supplied in paths.Where(path => !string.IsNullOrWhiteSpace(path))
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path;
                try { path = Path.GetFullPath(supplied); }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
                { failed.Add(supplied); continue; }
                if (!files.IsSupported(path)) { unsupported++; continue; }
                if (known.Contains(path)) { existing++; continue; }
                try
                {
                    var metadata = await files.InspectAsync(path, cancellationToken);
                    if (metadata.Width == 0 || metadata.Height == 0 || !files.FileExists(path))
                        throw new WallpaperLibraryException("The image is unavailable or has invalid dimensions.");
                    updated.Add(new(Guid.NewGuid(), path, metadata.FileName, metadata.Width, metadata.Height,
                        _time.GetUtcNow()));
                    known.Add(path);
                    added++;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch { failed.Add(path); }
            }
            if (added > 0)
            {
                updated = updated.OrderBy(item => item.FileName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToList();
                await store.SaveAsync(updated, cancellationToken);
                _items = updated.ToArray();
            }
            return new(added, existing, unsupported, failed.AsReadOnly());
        }
        finally { _gate.Release(); }
    }

    public async Task<WallpaperImportResult> ImportFolderAsync(string path,
        CancellationToken cancellationToken = default) =>
        await ImportFilesAsync(await files.FindInFolderAsync(path, cancellationToken), cancellationToken);

    public IReadOnlyList<WallpaperLibraryEntry> Search(string? query = null,
        WallpaperOrientationFilter orientation = WallpaperOrientationFilter.All)
    {
        var text = query?.Trim();
        return _items.Where(item => string.IsNullOrEmpty(text)
                    || item.FileName.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Where(item => orientation == WallpaperOrientationFilter.All
                || string.Equals(item.Orientation.ToString(), orientation.ToString(), StringComparison.Ordinal))
            .OrderBy(item => item.FileName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .Select(item => new WallpaperLibraryEntry(item, files.FileExists(item.Path)))
            .ToArray();
    }

    public WallpaperLibraryItem? Find(Guid id) => _items.SingleOrDefault(item => item.Id == id);
}

public sealed class WallpaperApplyService(IWallpaperProvider wallpapers, IWallpaperStore assignments,
    IWallpaperImageCatalog files, IDisplayConvergenceSource? convergence = null, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<WallpaperApplyResult> ApplyAsync(DisplayIdentity targetId, WallpaperLibraryItem image,
        DisplaySnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(snapshot);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!Path.IsPathFullyQualified(image.Path) || !files.IsSupported(image.Path) || !files.FileExists(image.Path))
                return new(false, "The selected wallpaper file is unavailable.");
            try
            {
                var metadata = await files.InspectAsync(image.Path, cancellationToken);
                if (metadata.Width == 0 || metadata.Height == 0)
                    return new(false, "The selected wallpaper file is not a usable image.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch { return new(false, "The selected wallpaper file is not a usable image."); }

            var targets = snapshot.Displays.Where(entry => entry.Identity?.Id == targetId
                && WallpaperReconciliationService.IsEligible(entry)).ToArray();
            if (targets.Length != 1)
                return new(false, "The selected physical display is disconnected or cannot be resolved safely.");
            var target = targets[0];

            try { await wallpapers.ApplyAsync(target, image.Path, cancellationToken); }
            catch (WallpaperException exception) { return new(false, exception.Message); }

            WallpaperInspection readback;
            try { readback = await wallpapers.InspectAsync(snapshot.Displays, cancellationToken); }
            catch (WallpaperException exception) { return new(false, "Wallpaper changed, but verification failed: " + exception.Message); }
            var observed = readback.Observations.Where(item => item.EnumerationId == target.Display.EnumerationId).ToArray();
            if (observed.Length != 1 || observed[0].State != WallpaperReadState.Image
                || !SamePath(observed[0].Path, image.Path))
                return new(false, "Windows did not confirm the requested wallpaper on the selected display.");

            await using var session = await assignments.OpenAsync(cancellationToken);
            var updated = session.Assignments.ToDictionary(item => item.DisplayId);
            var now = _time.GetUtcNow();
            updated[targetId] = new(targetId, image.Path,
                updated.GetValueOrDefault(targetId)?.FirstAssigned ?? now, now,
                updated.GetValueOrDefault(targetId)?.LastRestored);
            await session.SaveAsync(updated.Values.OrderBy(item => item.DisplayId.Value).ToArray(), cancellationToken);
            convergence?.BeginConvergence();
            return new(true, $"Wallpaper applied to {target.Display.Name}.");
        }
        finally { _gate.Release(); }
    }

    private static bool SamePath(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
