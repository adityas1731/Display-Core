using DisplayCore.Core.Displays;

namespace DisplayCore.Application.Presentation;

public sealed record DisplayAlias(DisplayIdentity DisplayId, string? Name, int? Number = null);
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
    public int ResolveNumber(DisplayIdentity? id, int windowsNumber) =>
        _aliases.SingleOrDefault(item => item.DisplayId == id)?.Number ?? windowsNumber;
    public int? NumberOverride(DisplayIdentity id) =>
        _aliases.SingleOrDefault(item => item.DisplayId == id)?.Number;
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
    public static int ValidateNumber(int number)
    {
        if (number is < 1 or > 99)
            throw new DisplayAliasException("Use a display number from 1 to 99.");
        return number;
    }
    public async Task SetAsync(DisplayIdentity id, string? name, CancellationToken cancellationToken = default)
    {
        var current = _aliases.SingleOrDefault(item => item.DisplayId == id);
        await SetAsync(id, name, current?.Number, cancellationToken);
    }
    public async Task SetNumberAsync(DisplayIdentity id, int? number,
        CancellationToken cancellationToken = default)
    {
        var current = _aliases.SingleOrDefault(item => item.DisplayId == id);
        await SetAsync(id, current?.Name, number, cancellationToken);
    }
    public async Task SetAsync(DisplayIdentity id, string? name, int? number,
        CancellationToken cancellationToken = default)
    {
        if (id.Value == Guid.Empty) throw new DisplayAliasException("Select a known display.");
        var validated = name is null ? null : Validate(name);
        int? validatedNumber = number is null ? null : ValidateNumber(number.Value);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_loadFailed) throw new DisplayAliasException("Display labels could not be loaded; the existing file is preserved.");
            var next = _aliases.Where(item => item.DisplayId != id).ToList();
            if (validated is not null || validatedNumber is not null)
                next.Add(new(id, validated, validatedNumber));
            await store.SaveAsync(next, cancellationToken);
            _aliases = next.ToArray();
        }
        finally { _gate.Release(); }
    }
}
