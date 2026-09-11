using DisplayCore.Core.Displays;

namespace DisplayCore.Application.Presentation;

public sealed record DisplayAlias(DisplayIdentity DisplayId, string Name);
public interface IDisplayAliasStore
{
    Task<IReadOnlyList<DisplayAlias>> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(IReadOnlyList<DisplayAlias> aliases, CancellationToken cancellationToken = default);
}
public sealed class DisplayAliasException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Presentation names only. Hardware evidence and profile identities are never changed.</summary>
public sealed class DisplayAliases(IDisplayAliasStore store)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<DisplayAlias> _aliases = [];
    private bool _loadFailed;
    public string Resolve(DisplayIdentity? id, string detectedName) =>
        _aliases.SingleOrDefault(item => item.DisplayId == id)?.Name ?? detectedName;
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try { _aliases = await store.LoadAsync(cancellationToken); _loadFailed = false; }
        catch { _loadFailed = true; throw; }
        finally { _gate.Release(); }
    }
    public static string Validate(string name)
    {
        if (name.Any(char.IsControl) || string.IsNullOrWhiteSpace(name) || name.Trim().Length > 60)
            throw new DisplayAliasException("Use 1–60 characters without control characters.");
        return name.Trim();
    }
    public async Task SetAsync(DisplayIdentity id, string? name, CancellationToken cancellationToken = default)
    {
        if (id.Value == Guid.Empty) throw new DisplayAliasException("Select a known display.");
        var validated = name is null ? null : Validate(name);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_loadFailed) throw new DisplayAliasException("Display names could not be loaded; the existing file is preserved.");
            var next = _aliases.Where(item => item.DisplayId != id).ToList();
            if (validated is not null) next.Add(new(id, validated));
            await store.SaveAsync(next, cancellationToken);
            _aliases = next.ToArray();
        }
        finally { _gate.Release(); }
    }
}
