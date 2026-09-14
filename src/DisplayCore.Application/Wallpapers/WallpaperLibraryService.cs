using DisplayCore.Application.Displays;
using DisplayCore.Core.Displays;
using DisplayCore.Core.Wallpapers;

namespace DisplayCore.Application.Wallpapers;

public enum WallpaperOrientationFilter { All, Landscape, Portrait, Square }
public sealed record WallpaperImageMetadata(string Path, string FileName, uint Width, uint Height);
public sealed record WallpaperLibraryEntry(WallpaperLibraryItem Item, bool IsAvailable);
public sealed record WallpaperImportResult(int Added, int AlreadyImported, int Unsupported, IReadOnlyList<string> Failed);
public sealed record WallpaperApplyResult(bool Succeeded, string Message);
public sealed record WallpaperTargetApplyResult(DisplayIdentity DisplayId, bool Succeeded, string Message);
public sealed record WallpaperBatchApplyResult(IReadOnlyList<WallpaperTargetApplyResult> Results)
{
    public bool Succeeded => Results.Count > 0 && Results.All(result => result.Succeeded);
    public int SucceededCount => Results.Count(result => result.Succeeded);
    public int FailedCount => Results.Count - SucceededCount;
}

public sealed class WallpaperLibrarySelection
{
    private readonly HashSet<Guid> _selected = [];
    public bool IsActive { get; private set; }
    public bool HasSelection => IsActive && _selected.Count > 0;
    public IReadOnlySet<Guid> Selected => _selected;

    public void Begin()
    {
        _selected.Clear();
        IsActive = true;
    }

    public bool Toggle(Guid id)
    {
        if (!IsActive || id == Guid.Empty) return false;
        if (!_selected.Add(id)) _selected.Remove(id);
        if (_selected.Count == 0) IsActive = false;
        return true;
    }

    public void Select(IEnumerable<Guid> ids)
    {
        foreach (var id in ids.Where(id => id != Guid.Empty))
            _selected.Add(id);
        IsActive = _selected.Count > 0;
    }

    public void Deselect(IEnumerable<Guid> ids)
    {
        foreach (var id in ids)
            _selected.Remove(id);
        IsActive = _selected.Count > 0;
    }

    public void Cancel()
    {
        _selected.Clear();
        IsActive = false;
    }
}

public sealed class WallpaperInteractionState
{
    public Guid? ApplySelection { get; private set; }
    public WallpaperLibrarySelection Removal { get; } = new();

    public void EnterPage() => Removal.Cancel();
    public void SelectForApply(Guid id)
    {
        if (id != Guid.Empty) ApplySelection = id;
    }

    public void SelectTile(Guid id)
    {
        if (id == Guid.Empty) return;
        SelectForApply(id);
        Removal.Select([id]);
    }

    public void ClearApply() => ApplySelection = null;
}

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

    public async Task<int> RemoveAsync(IEnumerable<Guid> ids,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var requested = ids.Where(id => id != Guid.Empty).ToHashSet();
        if (requested.Count == 0) return 0;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var updated = _items.Where(item => !requested.Contains(item.Id)).ToArray();
            var removed = _items.Length - updated.Length;
            if (removed == 0) return 0;
            await store.SaveAsync(updated, cancellationToken);
            _items = updated;
            return removed;
        }
        finally { _gate.Release(); }
    }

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

public sealed class WallpaperApplyService(IDisplayProvider displays, IWallpaperProvider wallpapers, IWallpaperStore assignments,
    IWallpaperImageCatalog files, IDisplayConvergenceSource? convergence = null, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<WallpaperBatchApplyResult> ApplyManyAsync(
        IEnumerable<DisplayIdentity> targetIds, WallpaperLibraryItem image,
        DisplaySnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetIds);
        var results = new List<WallpaperTargetApplyResult>();
        foreach (var targetId in targetIds.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await ApplyAsync(targetId, image, snapshot, cancellationToken);
            results.Add(new(targetId, result.Succeeded, result.Message));
        }
        return new(results.AsReadOnly());
    }

    public async Task<WallpaperApplyResult> ApplyAsync(DisplayIdentity targetId, WallpaperLibraryItem image,
        DisplaySnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(snapshot);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!Path.IsPathFullyQualified(image.Path) || !files.IsSupported(image.Path) || !files.FileExists(image.Path))
                return new(false, "The original image can no longer be found on this PC.");
            try
            {
                var metadata = await files.InspectAsync(image.Path, cancellationToken);
                if (metadata.Width == 0 || metadata.Height == 0)
                    return new(false, "The selected wallpaper file is not a usable image.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch { return new(false, "The selected wallpaper file is not a usable image."); }

            DisplaySnapshot current;
            try { current = await displays.GetDisplaysAsync(cancellationToken); }
            catch (DisplayDiscoveryException)
            { return new(false, "DisplayCore couldn't safely refresh the connected displays."); }
            var target = ResolveTarget(targetId, current);
            if (target is null)
                return new(false, "The selected physical display is disconnected or cannot be resolved safely.");

            try { await wallpapers.ApplyAsync(target, image.Path, cancellationToken); }
            catch (WallpaperTransientException)
            { return new(false, "Wallpaper control is temporarily unavailable for that display. Try again in a moment."); }
            catch (WallpaperException) { return new(false, "Windows couldn't apply the wallpaper to that display."); }

            WallpaperInspection readback;
            DisplaySnapshot verifiedSnapshot;
            try
            {
                verifiedSnapshot = await displays.GetDisplaysAsync(cancellationToken);
                var verifiedTarget = ResolveTarget(targetId, verifiedSnapshot);
                if (verifiedTarget is null)
                    return new(false, "Wallpaper changed, but the selected physical display disconnected before verification.");
                target = verifiedTarget;
                readback = await wallpapers.InspectAsync(verifiedSnapshot.Displays, cancellationToken);
            }
            catch (DisplayDiscoveryException)
            { return new(false, "Windows applied the request, but DisplayCore couldn't verify the result."); }
            catch (WallpaperException)
            { return new(false, "Windows applied the request, but DisplayCore couldn't verify the result."); }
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

    private static DisplayEntry? ResolveTarget(DisplayIdentity targetId, DisplaySnapshot snapshot)
    {
        var targets = snapshot.Displays.Where(entry => entry.Identity?.Id == targetId
            && WallpaperReconciliationService.IsEligible(entry)).ToArray();
        return targets.Length == 1 ? targets[0] : null;
    }
}
