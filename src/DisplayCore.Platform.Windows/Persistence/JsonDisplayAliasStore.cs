using System.Text.Json;
using DisplayCore.Application.Presentation;

namespace DisplayCore.Platform.Windows.Persistence;

public sealed class JsonDisplayAliasStore(string path) : IDisplayAliasStore
{
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "DisplayCore", "display-aliases.json");
    private sealed record Document(int SchemaVersion, DisplayAlias[] Aliases);
    private static void Validate(IReadOnlyList<DisplayAlias>? aliases)
    {
        if (aliases is null || aliases.Count > 4096 || aliases.Any(a => a is null || a.DisplayId.Value == Guid.Empty
            || (a.Name is null && a.Number is null)) || aliases.Select(a => a.DisplayId).Distinct().Count() != aliases.Count)
            throw new DisplayAliasException("Invalid display labels; original file preserved.");
        foreach (var alias in aliases)
        {
            if (alias.Name is not null && DisplayAliases.Validate(alias.Name) != alias.Name)
                throw new DisplayAliasException("Invalid display name.");
            if (alias.Number is { } number && DisplayAliases.ValidateNumber(number) != number)
                throw new DisplayAliasException("Invalid display number.");
        }
    }
    public async Task<IReadOnlyList<DisplayAlias>> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path)) return [];
        try
        {
            await using var stream = File.OpenRead(path);
            if (stream.Length > 1024 * 1024) throw new DisplayAliasException("Display name file is too large.");
            var document = await JsonSerializer.DeserializeAsync<Document>(stream, cancellationToken: cancellationToken);
            if (document?.SchemaVersion is not (1 or 2))
                throw new DisplayAliasException("Unsupported display label schema.");
            Validate(document.Aliases);
            return document.Aliases;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { throw new DisplayAliasException("Cannot load display names; original file preserved.", ex); }
    }
    public async Task SaveAsync(IReadOnlyList<DisplayAlias> aliases, CancellationToken cancellationToken = default)
    {
        Validate(aliases);
        var full = Path.GetFullPath(path);
        var temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, new Document(2, aliases.ToArray()), cancellationToken: cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(full)) File.Replace(temporary, full, full + ".bak");
            else File.Move(temporary, full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new DisplayAliasException("Cannot save display names.", ex); }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
