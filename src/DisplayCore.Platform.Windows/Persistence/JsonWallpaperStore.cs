using System.Text.Json;
using DisplayCore.Application.Wallpapers;
using DisplayCore.Core.Wallpapers;

namespace DisplayCore.Platform.Windows.Persistence;

public sealed class JsonWallpaperStore(string filePath) : IWallpaperStore
{
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DisplayCore", "wallpapers.json");
    private const int MaxBytes = 4 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private sealed record Document(int SchemaVersion, WallpaperAssignment[] Assignments);

    public async Task<IWallpaperStoreSession> OpenAsync(CancellationToken cancellationToken = default)
    {
        FileStream? ownership = null;
        try
        {
            var path = Path.GetFullPath(filePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            for (var attempt = 0; ownership is null; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try { ownership = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) when (attempt < 20) { await Task.Delay(100, cancellationToken); }
            }
            WallpaperAssignment[] assignments = [];
            if (File.Exists(path))
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length > MaxBytes) throw new WallpaperException("Wallpaper registry exceeds the size limit; original preserved.");
                var document = await JsonSerializer.DeserializeAsync<Document>(stream, Options, cancellationToken);
                if (document is null || document.SchemaVersion != 1) throw new WallpaperException("Unsupported wallpaper registry schema; original preserved.");
                Validate(document.Assignments);
                assignments = document.Assignments;
            }
            return new Session(path, ownership, assignments);
        }
        catch (Exception exception)
        {
            ownership?.Dispose();
            if (exception is IOException or UnauthorizedAccessException or JsonException)
                throw new WallpaperException("Cannot read/lock wallpaper registry; original preserved. " + exception.Message, exception);
            throw;
        }
    }

    private static void Validate(IReadOnlyList<WallpaperAssignment>? assignments)
    {
        if (assignments is null || assignments.Count > 4096 || assignments.Any(a => a is null || a.DisplayId.Value == Guid.Empty
            || a.FirstAssigned == default || a.LastConfirmed < a.FirstAssigned || a.LastRestored < a.FirstAssigned
            || (a.Path is not null && (string.IsNullOrWhiteSpace(a.Path) || a.Path.Length > 32767 || a.Path.Contains('\0') || !Path.IsPathFullyQualified(a.Path))))
            || assignments.Select(a => a.DisplayId).Distinct().Count() != assignments.Count)
            throw new WallpaperException("Invalid wallpaper registry content; original preserved.");
    }

    private sealed class Session(string path, FileStream ownership, WallpaperAssignment[] assignments) : IWallpaperStoreSession
    {
        private bool _disposed;
        public IReadOnlyList<WallpaperAssignment> Assignments { get; } = Array.AsReadOnly(assignments);
        public async Task SaveAsync(IReadOnlyList<WallpaperAssignment> updated, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Validate(updated);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, updated.ToArray()), Options);
                if (bytes.Length > MaxBytes) throw new WallpaperException("Wallpaper registry exceeds the size limit; save cancelled.");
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
            { throw new WallpaperException("Cannot save wallpaper registry; no unpersisted assignments exposed. " + exception.Message, exception); }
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
