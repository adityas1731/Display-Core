using Microsoft.UI.Xaml.Media.Imaging;
using DisplayCore.Application.Presentation;

namespace DisplayCore.App.Controls;

internal static class WallpaperImageSourceCache
{
    private const int Capacity = 48;
    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> Recent = new();

    internal static BitmapImage? Get(string? path, int decodePixelWidth)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var normalizedWidth = ProfilePreviewPresentation.DecodePixelWidth(decodePixelWidth);
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                RemovePath(path);
                return null;
            }

            var fullPath = file.FullName;
            var key = $"{normalizedWidth}|{fullPath}";
            if (Entries.TryGetValue(key, out var cached)
                && cached.Length == file.Length && cached.LastWriteUtc == file.LastWriteTimeUtc)
            {
                Touch(key, cached.Node);
                return cached.Source;
            }

            if (cached is not null) Remove(key, cached);
            var node = Recent.AddFirst(key);
            var source = new BitmapImage { DecodePixelWidth = normalizedWidth };
            source.UriSource = new Uri(fullPath);
            Entries[key] = new(source, file.Length, file.LastWriteTimeUtc, node);
            while (Entries.Count > Capacity && Recent.Last is { } last)
                if (Entries.TryGetValue(last.Value, out var oldest)) Remove(last.Value, oldest);
            return source;
        }
        catch (Exception) when (path is not null)
        {
            RemovePath(path);
            return null;
        }
    }

    internal static void Invalidate(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { RemovePath(path); }
        catch (Exception) { }
    }

    private static void Touch(string key, LinkedListNode<string> node)
    {
        Recent.Remove(node);
        Recent.AddFirst(node);
    }

    private static void RemovePath(string path)
    {
        var suffix = "|" + Path.GetFullPath(path);
        foreach (var pair in Entries.Where(pair => pair.Key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)).ToArray())
            Remove(pair.Key, pair.Value);
    }

    private static void Remove(string key, Entry entry)
    {
        Entries.Remove(key);
        Recent.Remove(entry.Node);
    }

    private sealed record Entry(BitmapImage Source, long Length, DateTime LastWriteUtc,
        LinkedListNode<string> Node);
}
